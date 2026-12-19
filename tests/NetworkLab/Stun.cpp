#include <winsock2.h>
#include <ws2tcpip.h>
#include <bcrypt.h>
#include <cstdio>
#include <cstring>
#include <future>
#pragma comment(lib,"ws2_32.lib")
#pragma comment(lib,"bcrypt.lib")

// Minimal RFC 5389 Binding request. Do not log the external address.
static bool probe(const char* server, const char* source) {
    sockaddr_in remote{}, local{};
    remote.sin_family = local.sin_family = AF_INET;
    remote.sin_port = htons(3478);
    if (inet_pton(AF_INET, server, &remote.sin_addr) != 1 ||
        (source && inet_pton(AF_INET, source, &local.sin_addr) != 1)) return false;
    SOCKET s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (s == INVALID_SOCKET) return false;
    unsigned char request[20] = {0,1,0,0,0x21,0x12,0xa4,0x42};
    unsigned char response[1024]{};
    int timeout = 4000;
    bool ok = BCryptGenRandom(nullptr, request + 8, 12, BCRYPT_USE_SYSTEM_PREFERRED_RNG) == 0 &&
        !setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<char*>(&timeout), sizeof(timeout)) &&
        !bind(s, reinterpret_cast<sockaddr*>(&local), sizeof(local)) &&
        !connect(s, reinterpret_cast<sockaddr*>(&remote), sizeof(remote)) &&
        send(s, reinterpret_cast<char*>(request), sizeof(request), 0) == sizeof(request) &&
        recv(s, reinterpret_cast<char*>(response), sizeof(response), 0) >= 20 &&
        response[0] == 1 && response[1] == 1 && !memcmp(request + 4, response + 4, 16);
    auto error = WSAGetLastError();
    closesocket(s);
    if (ok) puts("STUN reply matched");
    else printf("STUN failed, WSA=%d\n", error);
    return ok;
}

int main(int argc, char** argv) {
    WSADATA data{};
    if (argc < 2 || argc > 3 || WSAStartup(MAKEWORD(2,2), &data)) return 2;
    const char* source = argc == 3 ? argv[2] : nullptr;
    auto first = std::async(std::launch::async, probe, argv[1], source);
    bool second = probe(argv[1], source);
    bool both = first.get() && second;
    WSACleanup();
    return both ? 0 : 1;
}
