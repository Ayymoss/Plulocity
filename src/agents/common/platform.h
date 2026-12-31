// What differs between Windows, where most of these servers run, and Linux.
#pragma once
#include <algorithm>
#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <string>
#include <thread>

#ifdef _WIN32
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
using socket_t = SOCKET;
using socklen_t = int;
constexpr socket_t no_socket = INVALID_SOCKET;
constexpr char separator = '\\';
constexpr int no_signal = 0;
#else
#include <arpa/inet.h>
#include <cerrno>
#include <fcntl.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <poll.h>
#include <pthread.h>
#include <signal.h>
#include <sys/mman.h>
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

// What is asked to be cleaned up when the program ends. Nothing is: the game may still be running its frames then, and our
// threads are, so taking anything away from them crashes a server that is only being stopped.
extern "C" int __cxa_atexit(void (*)(void*), void*, void*) noexcept { return 0; }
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

// Makes a file of that alone.
bool leave_word(const std::string& path, const std::string& text = "") {
#ifdef _WIN32
    // Under Wine, a path as Linux has it.
    std::string name = path;
    if (name.starts_with('/')) { std::replace(name.begin(), name.end(), '/', '\\'); name = "\\\\?\\unix" + name; }
    const HANDLE file = CreateFileA(name.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    DWORD written;
    const bool done = text.empty() || WriteFile(file, text.data(), static_cast<DWORD>(text.size()), &written, nullptr);
    CloseHandle(file);
#else
    const int file = open(path.c_str(), O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0600);
    if (file < 0) return false;
    const bool done = text.empty() || write(file, text.data(), text.size()) > 0;
    close(file);
#endif
    return done;
}

// For as long as the program runs. A signal to stop the server is for the game's own thread, which would otherwise go on
// while it is being taken down from this one. Threads that this one starts are the same.
template <typename... T> void in_background(T... what) {
#ifndef _WIN32
    sigset_t others, before;
    sigfillset(&others);
    for (const int crash : {SIGSEGV, SIGBUS, SIGFPE, SIGILL, SIGABRT}) sigdelset(&others, crash);
    pthread_sigmask(SIG_BLOCK, &others, &before);
#endif
    std::thread(what...).detach();
#ifndef _WIN32
    pthread_sigmask(SIG_SETMASK, &before, nullptr);
#endif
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

void do_not_wait(socket_t s) {
#ifdef _WIN32
    u_long yes = 1;
    ioctlsocket(s, FIONBIO, &yes);
#else
    fcntl(s, F_SETFL, fcntl(s, F_GETFL) | O_NONBLOCK);
#endif
}

// After something was not done because it would have had to wait.
bool would_wait() {
#ifdef _WIN32
    return WSAGetLastError() == WSAEWOULDBLOCK;
#else
    return errno == EAGAIN || errno == EWOULDBLOCK || errno == EINTR;
#endif
}

// Not with select, which cannot do it for a server that has many files open.
bool wait_until_ready(socket_t s, bool to_write, int limit) {
#ifdef _WIN32
    WSAPOLLFD one{s, static_cast<SHORT>(to_write ? POLLOUT : POLLIN), 0};
    return WSAPoll(&one, 1, limit) > 0;
#else
    pollfd one{s, static_cast<short>(to_write ? POLLOUT : POLLIN), 0};
    return poll(&one, 1, limit) > 0 || errno == EINTR;
#endif
}

}  // namespace
