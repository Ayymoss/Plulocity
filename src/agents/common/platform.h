// What differs between Windows, where most of these servers run, and Linux.
#pragma once
#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <string>

#ifdef _WIN32
#include <winsock2.h>
#include <windows.h>
using socket_t = SOCKET;
using socklen_t = int;
constexpr socket_t no_socket = INVALID_SOCKET;
constexpr char separator = '\\';
constexpr int no_signal = 0;
#else
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <sys/mman.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <unistd.h>
#ifndef __cdecl
#define __cdecl  // what everything there is anyway
#endif
using socket_t = int;
constexpr socket_t no_socket = -1;
constexpr char separator = '/';
constexpr int no_signal = MSG_NOSIGNAL;  // or a proxy that hangs up would end the server
#endif

namespace {

std::uint32_t milliseconds() {
    using namespace std::chrono;
    return static_cast<std::uint32_t>(duration_cast<std::chrono::milliseconds>(steady_clock::now().time_since_epoch()).count());
}

std::string env(const char* name) {
    const char* value = std::getenv(name);
    return value ? value : "";
}

void start_sockets() {
#ifdef _WIN32
    WSADATA data;
    WSAStartup(MAKEWORD(2, 2), &data);
#endif
}

void close_socket(socket_t s) {
#ifdef _WIN32
    shutdown(s, SD_SEND);
    closesocket(s);
#else
    shutdown(s, SHUT_WR);
    close(s);
#endif
}

void limit_waiting(socket_t s, int seconds) {
#ifdef _WIN32
    DWORD limit = seconds * 1000;
#else
    timeval limit{seconds, 0};
#endif
    for (const int option : {SO_RCVTIMEO, SO_SNDTIMEO}) setsockopt(s, SOL_SOCKET, option, reinterpret_cast<char*>(&limit), sizeof limit);
}

}  // namespace
