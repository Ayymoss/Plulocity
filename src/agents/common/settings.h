// The games' settings ("dvars") as text. They are of several types, and the engines' own functions for reading one as text
// return whatever is there as an address, also for a number.
#pragma once
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace engine {

// In the order that all engines have them, though newer ones begin with one more, "invalid".
enum class setting_type { on_or_off, number, two_numbers, three_numbers, four_numbers, integer, choice, text, color, long_integer, long_unsigned };

// Whether there was one of that name when one was last asked for. Always true in engines that do not say.
inline bool has_setting = true;

// Good until a number of others have been asked for. Empty if there is no such type.
inline const char* setting_text(setting_type type, const void* value, int choices, const char* const* names) {
    constexpr unsigned most = 32;
    static char texts[most][96];
    static std::atomic<unsigned> turn;
    if (type == setting_type::text) {
        const char* text;
        std::memcpy(&text, value, sizeof text);
        return text ? text : "";
    }
    char* const out = texts[turn++ % most];
    constexpr std::size_t size = sizeof texts[0];
    *out = 0;
    std::int32_t integer;
    std::memcpy(&integer, value, sizeof integer);
    const auto numbers = [&](int count) {
        float all[4] = {};
        std::memcpy(all, value, count * sizeof *all);
        for (int i = 0, at = 0; i < count; ++i) at += std::snprintf(out + at, size - at, i ? " %g" : "%g", static_cast<double>(all[i]));
    };
    switch (type) {
        case setting_type::on_or_off: std::snprintf(out, size, "%d", *static_cast<const bool*>(value)); break;
        case setting_type::number: numbers(1); break;
        case setting_type::two_numbers: numbers(2); break;
        case setting_type::three_numbers: numbers(3); break;
        case setting_type::four_numbers: numbers(4); break;
        case setting_type::integer: std::snprintf(out, size, "%d", integer); break;
        case setting_type::choice: return integer >= 0 && integer < choices && names && names[integer] ? names[integer] : "";
        case setting_type::color: {
            const auto* c = static_cast<const std::uint8_t*>(value);
            std::snprintf(out, size, "%.3g %.3g %.3g %.3g", c[0] / 255.0, c[1] / 255.0, c[2] / 255.0, c[3] / 255.0);
            break;
        }
        case setting_type::long_integer: case setting_type::long_unsigned: {
            long long number;
            std::memcpy(&number, value, sizeof number);
            std::snprintf(out, size, type == setting_type::long_integer ? "%lld" : "%llu", number);
            break;
        }
        default: break;
    }
    return out;
}

// Of one that has its value, two more like it and then its limits, which is how all engines have them.
//   first      the type's number for "on or off"
//   type, value  where these are in it. A value has the given size
template <typename type_field> const char* setting_text(const void* setting, std::uint32_t type, int first, std::uint32_t value, std::uint32_t size) {
    has_setting = setting;
    if (!setting) return "";
    const auto* const s = static_cast<const std::uint8_t*>(setting);
    const auto* const limits = s + value + 3 * size;
    type_field number;
    std::int32_t choices;
    const char* const* names;
    std::memcpy(&number, s + type, sizeof number);
    std::memcpy(&choices, limits, sizeof choices);
    std::memcpy(&names, limits + sizeof(void*), sizeof names);
    return setting_text(static_cast<setting_type>(static_cast<int>(number) - first), s + value, choices, names);
}

}  // namespace engine
