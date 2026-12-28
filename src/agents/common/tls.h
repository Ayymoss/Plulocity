// An encrypted connection with the proxy. The proxy opens it and yet has the server's part, so that nobody but the proxy
// needs a certificate. It counts by its fingerprint alone: names, dates and authorities are not looked at.
#pragma once
#include <algorithm>
#include <atomic>
#include <memory>
#include <mutex>

#include "mbedtls/ctr_drbg.h"
#include "mbedtls/entropy.h"
#include "mbedtls/sha256.h"
#include "mbedtls/ssl.h"
#include "platform.h"

namespace {

// ---- whom to trust ----

struct proxy_key { std::string fingerprint, secret; };

// "<fingerprint>.<secret>", and more of them after commas or spaces, for a change of keys without an outage.
std::vector<proxy_key> read_keys(const std::string& text) {
    std::vector<proxy_key> keys;
    for (std::size_t at = 0; at < text.size();) {
        const auto end = std::min(text.find_first_of(", \t\r\n", at), text.size());
        const auto one = text.substr(at, end - at);
        const auto dot = one.find('.');
        if (dot == 43 && one.size() > dot + 16) keys.push_back({one.substr(0, dot), one.substr(dot + 1)});
        at = end + 1;
    }
    return keys;
}

// As in addresses on the web, without padding.
std::string base64(const std::uint8_t* bytes, std::size_t size) {
    constexpr char letters[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
    std::string out;
    std::uint32_t held = 0;
    int bits = 0;
    for (std::size_t i = 0; i < size; ++i) {
        held = held << 8 | bytes[i];
        for (bits += 8; bits >= 6; bits -= 6) out += letters[held >> (bits - 6) & 63];
    }
    if (bits) out += letters[held << (6 - bits) & 63];
    return out;
}

// ---- the connection ----

class tls {
public:
    explicit tls(socket_t s) : socket_(s) {
        mbedtls_entropy_init(&entropy_);
        mbedtls_ctr_drbg_init(&random_);
        mbedtls_ssl_config_init(&config_);
        mbedtls_ssl_init(&ssl_);
        do_not_wait(s);
    }
    ~tls() {
        mbedtls_ssl_free(&ssl_);
        mbedtls_ssl_config_free(&config_);
        mbedtls_ctr_drbg_free(&random_);
        mbedtls_entropy_free(&entropy_);
        close_socket(socket_);
    }
    tls(const tls&) = delete;
    tls& operator=(const tls&) = delete;

    enum class outcome { trusted, not_tls, stranger };

    // Has the proxy prove that it is one of these. If so, `used` is which.
    outcome begin(const std::vector<proxy_key>& known, int limit) {
        known_ = &known;
        if (mbedtls_ctr_drbg_seed(&random_, mbedtls_entropy_func, &entropy_, nullptr, 0) || mbedtls_ssl_config_defaults(&config_, MBEDTLS_SSL_IS_CLIENT, MBEDTLS_SSL_TRANSPORT_STREAM, MBEDTLS_SSL_PRESET_DEFAULT)) return outcome::not_tls;
        mbedtls_ssl_conf_rng(&config_, mbedtls_ctr_drbg_random, &random_);
        mbedtls_ssl_conf_authmode(&config_, MBEDTLS_SSL_VERIFY_OPTIONAL);  // no authority is asked, only check
        mbedtls_ssl_conf_verify(&config_, check, this);
        if (mbedtls_ssl_setup(&ssl_, &config_) || mbedtls_ssl_set_hostname(&ssl_, nullptr)) return outcome::not_tls;
        mbedtls_ssl_set_bio(&ssl_, this, give, take, nullptr);
        const auto began = milliseconds();
        for (;;) {
            const int r = mbedtls_ssl_handshake(&ssl_);
            if (!r) return used ? outcome::trusted : outcome::stranger;
            const auto spent = static_cast<int>(milliseconds() - began);
            if (!is_waiting(r) || spent >= limit || !wait_for(r, limit - spent)) return !used && !shown.empty() ? outcome::stranger : outcome::not_tls;
        }
    }

    // One thread may read while another writes. Both return false once the connection is of no more use.
    bool read(char* to, std::size_t size, int limit) {
        for (auto last = milliseconds(); size;) {
            int r;
            { std::lock_guard guard(lock_); r = mbedtls_ssl_read(&ssl_, reinterpret_cast<unsigned char*>(to), size); }
            if (r > 0) { to += r; size -= r; last = milliseconds(); continue; }
            if (!is_waiting(r) || !wait_for(r, limit - static_cast<int>(milliseconds() - last))) return false;
        }
        return true;
    }
    bool write(std::string_view what, int limit) {
        for (auto last = milliseconds(); !what.empty();) {
            int r;
            { std::lock_guard guard(lock_); r = mbedtls_ssl_write(&ssl_, reinterpret_cast<const unsigned char*>(what.data()), what.size()); }
            if (r > 0) { what.remove_prefix(r); last = milliseconds(); continue; }
            if (!is_waiting(r) || !wait_for(r, limit - static_cast<int>(milliseconds() - last))) return false;
        }
        return true;
    }

    // Wakes up whoever waits for it. By any thread.
    void hang_up() { gone_ = true; shutdown(socket_, 2); }

    std::string shown;                // the fingerprint of whoever this is
    const proxy_key* used = nullptr;  // the key that fits it

private:
    static bool is_waiting(int r) { return r == MBEDTLS_ERR_SSL_WANT_READ || r == MBEDTLS_ERR_SSL_WANT_WRITE; }
    // Looks up now and then, as Windows does not tell those who wait that the connection was hung up here.
    bool wait_for(int r, int limit) const {
        constexpr int slice = 250;
        const auto began = milliseconds();
        while (!gone_) {
            const int left = limit - static_cast<int>(milliseconds() - began);
            if (left <= 0) return false;
            if (wait_until_ready(socket_, r == MBEDTLS_ERR_SSL_WANT_WRITE, std::min(left, slice))) return true;
        }
        return false;
    }

    static int give(void* p, const unsigned char* data, std::size_t size) {
        const auto r = send(static_cast<tls*>(p)->socket_, reinterpret_cast<const char*>(data), static_cast<int>(size), no_signal);
        return r > 0 ? static_cast<int>(r) : would_wait() ? MBEDTLS_ERR_SSL_WANT_WRITE : MBEDTLS_ERR_SSL_CONN_EOF;
    }
    static int take(void* p, unsigned char* data, std::size_t size) {
        const auto r = recv(static_cast<tls*>(p)->socket_, reinterpret_cast<char*>(data), static_cast<int>(size), 0);
        return r > 0 ? static_cast<int>(r) : r < 0 && would_wait() ? MBEDTLS_ERR_SSL_WANT_READ : MBEDTLS_ERR_SSL_CONN_EOF;
    }

    // In the middle of the handshake, before this server has said anything of its own.
    static int check(void* p, mbedtls_x509_crt* certificate, int depth, std::uint32_t* flags) {
        auto& self = *static_cast<tls*>(p);
        if (depth) return MBEDTLS_ERR_X509_FATAL_ERROR;  // one that vouches for another means nothing here
        std::uint8_t hash[32];
        mbedtls_sha256(certificate->raw.p, certificate->raw.len, hash, 0);
        self.shown = base64(hash, sizeof hash);
        for (const auto& key : *self.known_) if (key.fingerprint == self.shown) self.used = &key;
        if (!self.used) return MBEDTLS_ERR_X509_FATAL_ERROR;
        *flags = 0;
        return 0;
    }

    socket_t socket_;
    std::atomic<bool> gone_{false};
    std::mutex lock_;
    const std::vector<proxy_key>* known_ = nullptr;
    mbedtls_entropy_context entropy_;
    mbedtls_ctr_drbg_context random_;
    mbedtls_ssl_config config_;
    mbedtls_ssl_context ssl_;
};

}  // namespace
