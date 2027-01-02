// What the agent uses of the CoD4x server. It exports all of its functions, so these are found by
// name when the plugin loads, and loading fails with the name if one is not there.
#pragma once
#include <cstdint>

struct netadr { std::int32_t type, scope; std::uint16_t port, pad; std::int32_t sock; std::uint8_t ip[16]; };  // type 4 is IPv4, 5 is IPv6
static_assert(sizeof(netadr) == 0x20);

struct dvar;
struct scoreboard { std::int32_t score, deaths, kills, assists; };
struct plugin_info { std::int32_t handler_major, handler_minor, major, minor; char name[64], summary[128], description[1024]; };

extern "C" {
extern std::uint8_t svs[];
extern dvar* g_logTimeStampInSeconds;
extern std::uint8_t level[];
void G_LogPrintf(const char* format, ...);

// Its plugin interface.
void Plugin_Printf(const char* format, ...);
void Plugin_PrintWarning(const char* format, ...);
void Plugin_PrintError(const char* format, ...);
void Plugin_ChatPrintf(int slot, const char* format, ...);
scoreboard Plugin_GetClientScoreboard(int slot);
void Plugin_ScrAddFunction(const char* name, void (*function)());
void Plugin_ScrAddMethod(const char* name, void (*function)(int entity));
const char* Plugin_Scr_GetString(unsigned n);
void Plugin_Scr_AddInt(int value);
void Plugin_Scr_AddString(const char* text);
int Plugin_IsSvRunning();
int Plugin_GetSlotCount();
int Plugin_Cvar_VariableIntegerValue(const char* name);
void Plugin_Cvar_VariableStringBuffer(const char* name, char* out, std::size_t size);

// Not in that interface.
void* SV_GameClientNum(int slot);
const char* SV_GetGuid(unsigned slot, char* buffer, int size);
int SV_Cmd_Argc();
const char* SV_Cmd_Argv(int n);
void ClientCommand(int slot);
void SV_ExecuteClientCommand(void* client, const char* text, int allowed, int downloading);
void SV_SendServerCommandNoLoss(void* client, const char* format, ...);
void SV_SendClientSnapshot(void* client);
void SV_SendClientGameState(void* client);
void SV_UserinfoChanged(void* client);
void SV_DropClient(void* client, const char* reason);
void SV_FreeClientScriptId(void* client);
int SV_SetupReliableMessageProtocol(void* client);
void SV_SendReliableServerCommand(void* client, void* message);
void GScr_LoadScripts();
void Scr_EndLoadScripts();
void G_InitGame(int, int, int, int);
void Scr_StartupGameType();
int GScr_LoadScriptAndLabel(const char* script, const char* function, int is_needed);
int Scr_ExecThread(int handle, int arguments);
void Scr_FreeThread(unsigned short thread);
void SV_DisconnectReliableMessageProtocol(void* client);
unsigned Scr_AllocArray();
void* SV_GentityNum(int n);
const char* ClientConnect(int slot, short script_id);
void Netchan_Setup(int side, void* channel, netadr remote, unsigned qport, std::uint8_t* unsent, int unsent_size, std::uint8_t* fragments, int fragments_size);
netadr* NET_GetDefaultCommunicationSocket(int type);
int NET_CompareAdr(netadr* a, netadr* b);
int NET_CompareBaseAdr(netadr* a, netadr* b);
const char* NET_AdrToString(netadr* a);
const char* NET_AdrToStringMT(netadr* a, char* buffer, int size);
__attribute__((regparm(1))) void SV_DirectConnect(netadr* from);
__attribute__((regparm(1))) void SV_GetChallenge(netadr* from);
__attribute__((regparm(2))) void SV_ConnectionlessPacket(netadr* from, void* message);
void NET_OutOfBandPrint(int side, netadr* to, const char* format, ...);
__attribute__((regparm(2))) void SV_PacketEvent(netadr* from, void* message);
int SV_Frame(unsigned microseconds);
void SV_SendClientMessages();
__attribute__((regparm(2))) void SV_ExecuteClientMessage(void* client, void* message);
// Only for a quiet end, which is no reason not to load. Null if one is not there.
__attribute__((weak)) void SV_FinalMessage(const char* why, int is_translated);
__attribute__((weak)) void SV_Shutdown(const char* why);
__attribute__((weak)) void Com_Quit_f();
}
