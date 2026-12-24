// Requests from the proxy, one per TCP connection.
// A request is "<secret> <command> <arg> <length>\n" plus <length> payload bytes; the reply is
// "ok|err <length> <text>\n" plus payload.
#pragma once
#include "common.h"

namespace {

constexpr std::uint32_t max_payload = 1 << 20;

// ---- main thread handoff ----

std::mutex job_lock;
const request* job;
reply job_reply;
HANDLE job_done;

reply run_on_main_thread(const request& r) {
    ResetEvent(job_done);
    { std::lock_guard guard(job_lock); job = &r; }
    if (WaitForSingleObject(job_done, 5000) == WAIT_OBJECT_0) return std::move(job_reply);
    std::lock_guard guard(job_lock);
    if (!job) return std::move(job_reply);  // finished while we were timing out
    job = nullptr;
    return fail("server did not respond");
}

// ---- network thread ----

bool read_exact(SOCKET s, char* out, int length) {
    while (length > 0) {
        const int n = recv(s, out, length, 0);
        if (n <= 0) return false;
        out += n; length -= n;
    }
    return true;
}

void send_all(SOCKET s, const char* data, int length) {
    while (length > 0) {
        const int n = send(s, data, length, 0);
        if (n <= 0) return;
        data += n; length -= n;
    }
}

// Senders keep their side open until they have the reply, so a closed one has left.
bool abandoned(SOCKET s) {
    fd_set readable;
    FD_ZERO(&readable);
    FD_SET(s, &readable);
    timeval none{};
    char byte;
    return select(0, &readable, nullptr, nullptr, &none) == 1 && recv(s, &byte, 1, MSG_PEEK) <= 0;
}

void serve(SOCKET s) {
    // Both ways: this thread serves everyone, and a peer that has gone would hold it forever.
    DWORD timeout = 2000;
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<char*>(&timeout), sizeof timeout);
    setsockopt(s, SOL_SOCKET, SO_SNDTIMEO, reinterpret_cast<char*>(&timeout), sizeof timeout);
    std::string line;
    for (char ch; line.size() < 512 && read_exact(s, &ch, 1) && ch != '\n';) line += ch;

    char key[129] = {}, command[33] = {}, arg[65] = {};
    unsigned length = 0;
    if (std::sscanf(line.c_str(), "%128s %32s %64s %u", key, command, arg, &length) != 4 || secret != key || length > max_payload) return;

    request r{command, arg, std::vector<std::uint8_t>(length)};
    if (length && !read_exact(s, reinterpret_cast<char*>(r.payload.data()), static_cast<int>(length))) return;
    // After a freeze there is a queue of requests whose senders gave up. Acting on those
    // late does harm, and answering them keeps live ones waiting.
    if (abandoned(s)) return;
    const auto out = run_on_main_thread(r);
    const auto head = std::string(out.ok ? "ok " : "err ") + std::to_string(out.payload.size()) + " " + out.text + "\n";
    send_all(s, head.data(), static_cast<int>(head.size()));
    send_all(s, reinterpret_cast<const char*>(out.payload.data()), static_cast<int>(out.payload.size()));
}

DWORD WINAPI listen_thread(void* parameter) {
    WSADATA data;
    WSAStartup(MAKEWORD(2, 2), &data);
    const SOCKET listener = socket(AF_INET, SOCK_STREAM, 0);
    sockaddr_in address{};
    address.sin_family = AF_INET;
    address.sin_port = htons(static_cast<u_short>(reinterpret_cast<std::uintptr_t>(parameter)));
    if (bind(listener, reinterpret_cast<sockaddr*>(&address), sizeof address) || listen(listener, 128)) return 1;
    for (;;) {
        const SOCKET s = accept(listener, nullptr, nullptr);
        if (s == INVALID_SOCKET) { Sleep(100); continue; }
        serve(s);
        shutdown(s, SD_SEND);
        closesocket(s);
    }
}

}  // namespace
