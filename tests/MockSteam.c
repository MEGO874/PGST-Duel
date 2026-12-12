/* Test-only x64 ABI stub. Each process binds a random loopback port, no Steam client. */
#include <winsock2.h>
#include <windows.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#pragma comment(lib, "ws2_32.lib")
#define API __declspec(dllexport)
#define BASE 0x0110000100000000ULL
#define CHANNEL 0x50475354
#define REQUIRE(x) do { if (!(x)) ExitProcess(73); } while (0)

typedef struct { int type, bytes; uint64_t id; char reserved[120]; } Identity;
typedef struct { const void *data; int length; unsigned connection; Identity sender; } Message;
typedef struct { int user, type; void *param; int size; } Callback;
static SOCKET sock;
static uint64_t self, accepted;
static Identity pending;
static Message message;
static char payload[9000];
static int reading, callbackOpen, pollOnly;

API void SteamAPI_SteamNetworkingIdentity_SetSteamID64(Identity *v, uint64_t id) {
    v->type = 16; v->bytes = 8; v->id = id;
}
API uint64_t SteamAPI_SteamNetworkingIdentity_GetSteamID64(const Identity *v) {
    return v->type == 16 && v->bytes == 8 ? v->id : 0;
}
API int SteamAPI_InitFlat(char *err) {
    WSADATA wsa;
    struct sockaddr_in endpoint = {AF_INET};
    int len = sizeof(endpoint);
    u_long yes = 1;
    REQUIRE(!strcmp(getenv("SteamAppId"), "480") && !strcmp(getenv("SteamGameId"), "480"));
    REQUIRE(!WSAStartup(MAKEWORD(2,2), &wsa));
    sock = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    endpoint.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    REQUIRE(!bind(sock, (struct sockaddr *)&endpoint, len));
    REQUIRE(!getsockname(sock, (struct sockaddr *)&endpoint, &len));
    REQUIRE(!ioctlsocket(sock, FIONBIO, &yes));
    self = BASE + ntohs(endpoint.sin_port);
    pollOnly = !!getenv("PGST_MOCK_POLL");
    return 0;
}
API void SteamAPI_Shutdown(void) {
    REQUIRE(!reading && !callbackOpen);
    closesocket(sock); WSACleanup();
}

API void *SteamAPI_SteamNetworkingMessages_SteamAPI_v002(void) { return &self; }
API void *SteamAPI_SteamNetworkingUtils_SteamAPI_v004(void) { return &self; }
API void *SteamAPI_SteamUser_v023(void) { return &self; }
API void *SteamAPI_SteamFriends_v018(void) { return &self; }
API void *SteamAPI_SteamUtils_v010(void) { return &self; }
API void SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess(void *p) { REQUIRE(p == &self); }
API uint32_t SteamAPI_ISteamUtils_GetAppID(void *p) { return 480; }
API uint64_t SteamAPI_ISteamUser_GetSteamID(void *p) { return self; }
API unsigned char SteamAPI_ISteamUser_BLoggedOn(void *p) { return 1; }
API unsigned char SteamAPI_ISteamFriends_HasFriend(void *p, uint64_t id, int flags) {
    return p == &self && flags == 4 && id >= BASE + 1024 && id <= BASE + 65535;
}
API int SteamAPI_ISteamFriends_GetFriendCount(void *p, int flags) {
    return pollOnly && !!pending.id;
}
API uint64_t SteamAPI_ISteamFriends_GetFriendByIndex(void *p, int i, int flags) {
    REQUIRE(i == 0 && flags == 4);
    return pending.id;
}
API unsigned char SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser(void *p, Identity *id) {
    if (SteamAPI_SteamNetworkingIdentity_GetSteamID64(id) != pending.id) return 0;
    accepted = pending.id;
    pending.id = 0;
    return 1;
}
API unsigned char SteamAPI_ISteamNetworkingMessages_CloseSessionWithUser(void *p, Identity *id) {
    accepted = 0;
    return 1;
}
API int SteamAPI_ISteamNetworkingMessages_SendMessageToUser(void *p, Identity *id, char *data,
                                                          unsigned length, int flags, int channel) {
    struct sockaddr_in to = {AF_INET};
    REQUIRE(p == &self && flags == 9 && channel == CHANNEL);
    accepted = SteamAPI_SteamNetworkingIdentity_GetSteamID64(id);
    REQUIRE(SteamAPI_ISteamFriends_HasFriend(p, accepted, 4));
    to.sin_port = htons((unsigned short)(accepted - BASE));
    to.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    return sendto(sock, data, length, 0, (struct sockaddr *)&to, sizeof(to)) == (int)length;
}
API int SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel(void *p, int channel, Message **m, int max) {
    struct sockaddr_in from;
    int len = sizeof(from);
    REQUIRE(!reading && p == &self && max == 1 && channel == CHANNEL);
    if (!accepted) return 0;
    message.length = recvfrom(sock, payload, sizeof(payload), 0, (struct sockaddr *)&from, &len);
    if (message.length <= 0) return 0;
    message.data = payload;
    message.connection = 17;
    SteamAPI_SteamNetworkingIdentity_SetSteamID64(&message.sender, BASE + ntohs(from.sin_port));
    *m = &message;
    reading = 1;
    return 1;
}
API void SteamAPI_SteamNetworkingMessage_t_Release(Message *m) {
    REQUIRE(m == &message && reading); reading = 0;
}
API void SteamAPI_ManualDispatch_Init(void) {}
API int SteamAPI_GetHSteamPipe(void) { return 5; }
API void SteamAPI_ManualDispatch_RunFrame(int pipe) {
    struct sockaddr_in from;
    int len = sizeof(from);
    REQUIRE(pipe == 5 && !callbackOpen);
    if (!accepted && recvfrom(sock, payload, sizeof(payload), MSG_PEEK, (struct sockaddr *)&from, &len) > 0)
        SteamAPI_SteamNetworkingIdentity_SetSteamID64(&pending, BASE + ntohs(from.sin_port));
}
API unsigned char SteamAPI_ManualDispatch_GetNextCallback(int pipe, Callback *cb) {
    REQUIRE(pipe == 5 && !callbackOpen);
    if (pollOnly || !pending.id) return 0;
    cb->type = 1251; cb->param = &pending; cb->size = sizeof(pending);
    callbackOpen = 1;
    return 1;
}
API void SteamAPI_ManualDispatch_FreeLastCallback(int pipe) {
    REQUIRE(pipe == 5 && callbackOpen); callbackOpen = 0;
}
