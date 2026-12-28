// Messages as src/contract/link.proto has them, in the little of Protobuf that takes.
#pragma once
#include <cstdint>
#include <string>
#include <string_view>

namespace wire {

// What is 0 or empty is left out, as that is what a reader assumes.
class writer {
public:
    writer& number(int field, std::uint64_t value) { if (value) { put(static_cast<std::uint64_t>(field) << 3); put(value); } return *this; }
    writer& either_sign(int field, std::int64_t value) { return number(field, static_cast<std::uint64_t>(value) << 1 ^ static_cast<std::uint64_t>(value >> 63)); }  // "sint"
    writer& text(int field, std::string_view value) { return value.empty() ? *this : message(field, value); }
    writer& message(int field, std::string_view value) { put(static_cast<std::uint64_t>(field) << 3 | 2); put(value.size()); out.append(value); return *this; }
    std::string out;

private:
    void put(std::uint64_t value) {
        for (; value > 127; value >>= 7) out += static_cast<char>(value | 128);
        out += static_cast<char>(value);
    }
};

class reader {
public:
    explicit reader(std::string_view from) : left_(from) {}

    // False at the end, or if the rest makes no sense.
    bool next() {
        std::uint64_t key;
        if (left_.empty() || !take(key)) return false;
        field = static_cast<int>(key >> 3);
        value = 0;
        text = {};
        switch (key & 7) {
            case 0: return take(value);
            case 1: return skip(8);
            case 2: {
                std::uint64_t size;
                if (!take(size) || size > left_.size()) return false;
                text = left_.substr(0, static_cast<std::size_t>(size));
                left_.remove_prefix(static_cast<std::size_t>(size));
                return true;
            }
            case 5: return skip(4);
            default: return false;
        }
    }

    int field = 0;
    std::uint64_t value = 0;
    std::string_view text;

private:
    bool take(std::uint64_t& to) {
        to = 0;
        for (int shift = 0; shift < 64 && !left_.empty(); shift += 7) {
            const auto part = static_cast<std::uint8_t>(left_.front());
            left_.remove_prefix(1);
            to |= static_cast<std::uint64_t>(part & 127) << shift;
            if (part < 128) return true;
        }
        return false;
    }
    bool skip(std::size_t size) { if (size > left_.size()) return false; left_.remove_prefix(size); return true; }

    std::string_view left_;
};

// Names and such as Protobuf has them. The games write Windows' own set of characters for western Europe.
inline std::string utf8(std::string_view text) {
    constexpr std::uint16_t high[32] = {0x20AC, 0x81, 0x201A, 0x192, 0x201E, 0x2026, 0x2020, 0x2021, 0x2C6, 0x2030, 0x160, 0x2039, 0x152, 0x8D, 0x17D, 0x8F,
                                        0x90, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2013, 0x2014, 0x2DC, 0x2122, 0x161, 0x203A, 0x153, 0x9D, 0x17E, 0x178};
    std::string out;
    for (const char ch : text) {
        const auto byte = static_cast<std::uint8_t>(ch);
        const unsigned code = byte >= 0x80 && byte < 0xA0 ? high[byte - 0x80] : byte;
        if (code < 0x80) out += ch;
        else if (code < 0x800) { out += static_cast<char>(0xC0 | code >> 6); out += static_cast<char>(0x80 | (code & 63)); }
        else { out += static_cast<char>(0xE0 | code >> 12); out += static_cast<char>(0x80 | (code >> 6 & 63)); out += static_cast<char>(0x80 | (code & 63)); }
    }
    return out;
}

enum kind : std::uint64_t { hello = 1, state = 2, event = 3, command = 4, result = 5, alive = 6 };

struct envelope { std::uint64_t kind = 0, request = 0; std::string type, body; };

inline envelope read(std::string_view from) {
    envelope e;
    for (reader r(from); r.next();) switch (r.field) {
        case 1: e.kind = r.value; break;
        case 5: e.request = r.value; break;
        case 6: e.type = r.text; break;
        case 7: e.body = r.text; break;
    }
    return e;
}

}  // namespace wire
