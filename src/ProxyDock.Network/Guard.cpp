#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <iphlpapi.h>
#include <fwpmu.h>
#include <cstdio>
#include <filesystem>
#include <string_view>

#pragma comment(lib, "fwpuclnt.lib")
#pragma comment(lib, "iphlpapi.lib")
namespace fs = std::filesystem;

static GUID provider = {0xbb57ac3e,0x1c08,0x49c7,{0x96,0x66,0x26,0x78,0x40,0xc2,0x7d,0xa7}};
static GUID sublayer = {0xec354ab4,0x8adb,0x4777,{0xa3,0x5d,0x65,0xa2,0x8d,0x23,0x40,0x56}};
static wchar_t name[] = L"ProxyDock Guard";
static const GUID layers[] = {
    FWPM_LAYER_ALE_AUTH_CONNECT_V4, FWPM_LAYER_ALE_AUTH_CONNECT_V6,
    FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4, FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6
};

static void check(DWORD status) {
    if (status != ERROR_SUCCESS) throw status;
}

struct Engine {
    HANDLE handle{};
    bool pending{};
    ~Engine() {
        if (pending) FwpmTransactionAbort0(handle);
        if (handle) FwpmEngineClose0(handle);
    }
};

struct App {
    FWP_BYTE_BLOB* id{};
    ~App() { if (id) FwpmFreeMemory0(reinterpret_cast<void**>(&id)); }
};

static NET_LUID tunnel() {
    MIB_IF_ROW2 row{};
    check(ConvertInterfaceAliasToLuid(L"ProxyDockLab", &row.InterfaceLuid));
    check(GetIfEntry2(&row));
    auto description = std::wstring_view(row.Description);
    if (row.OperStatus != IfOperStatusUp || row.Type != IF_TYPE_PROP_VIRTUAL ||
        !(description.starts_with(L"Wintun") || description.starts_with(L"sing-tun Tunnel")))
        throw DWORD(ERROR_NOT_READY);
    return row.InterfaceLuid;
}

static void install(HANDLE engine, const wchar_t* file, bool preview, NET_LUID* tun) {
    fs::path path(file);
    if (!path.is_absolute() || path.native().starts_with(L"\\\\") ||
        _wcsicmp(path.extension().c_str(), L".exe") || !fs::is_regular_file(path))
        throw DWORD(ERROR_INVALID_PARAMETER);

    App app;
    check(FwpmGetAppIdFromFileName0(fs::canonical(path).c_str(), &app.id));
    FWPM_FILTER_CONDITION0 conditions[2]{};
    auto& condition = conditions[0];
    condition.fieldKey = FWPM_CONDITION_ALE_APP_ID;
    condition.matchType = FWP_MATCH_EQUAL;
    condition.conditionValue.type = FWP_BYTE_BLOB_TYPE;
    condition.conditionValue.byteBlob = app.id;
    if (tun) {
        auto& iface = conditions[1];
        iface.fieldKey = FWPM_CONDITION_IP_LOCAL_INTERFACE;
        iface.matchType = FWP_MATCH_EQUAL;
        iface.conditionValue.type = FWP_UINT64;
        iface.conditionValue.uint64 = &tun->Value;
    }
    for (auto& layer : layers) {
        FWPM_FILTER0 filter{};
        filter.displayData.name = name;
        filter.flags = tun ? 0 : FWPM_FILTER_FLAG_PERSISTENT;
        filter.providerKey = &provider;
        filter.layerKey = layer;
        filter.subLayerKey = sublayer;
        filter.weight.type = FWP_UINT8;
        filter.weight.uint8 = tun ? 15 : 0;
        // A soft permit in our own sublayer cannot override another provider's block.
        filter.action.type = tun ? FWP_ACTION_PERMIT : FWP_ACTION_BLOCK;
        filter.numFilterConditions = tun ? 2 : 1;
        filter.filterCondition = conditions;
        if (!preview) check(FwpmFilterAdd0(engine, &filter, nullptr, nullptr));
    }
    wprintf(L"%ls: %ls (4 ALE filters)\n", preview ? L"Preview" : L"Staged", file);
}

// The provider is dedicated to this single guard. Never delete by display name.
static void removeLayer(HANDLE engine, const GUID& layer) {
    FWPM_FILTER_ENUM_TEMPLATE0 query{};
    query.layerKey = layer;
    query.providerKey = &provider;
    query.enumType = FWP_FILTER_ENUM_FULLY_CONTAINED;
    query.actionMask = 0xffffffff;
    HANDLE cursor{};
    check(FwpmFilterCreateEnumHandle0(engine, &query, &cursor));
    for (;;) {
        FWPM_FILTER0** batch{};
        UINT32 count{};
        check(FwpmFilterEnum0(engine, cursor, 64, &batch, &count));
        DWORD status = ERROR_SUCCESS;
        for (UINT32 i = 0; i < count; ++i) {
            auto f = batch[i];
            if (f->providerKey && *f->providerKey == provider) {
                status = FwpmFilterDeleteByKey0(engine, &f->filterKey);
                if (status) break;
            }
        }
        if (batch) FwpmFreeMemory0(reinterpret_cast<void**>(&batch));
        check(status);
        if (count < 64) break;
    }
    check(FwpmFilterDestroyEnumHandle0(engine, cursor));
}

static void recover(HANDLE engine) {
    for (auto& layer : layers) removeLayer(engine, layer);
    auto result = FwpmSubLayerDeleteByKey0(engine, &sublayer);
    if (result != FWP_E_SUBLAYER_NOT_FOUND) check(result);
    result = FwpmProviderDeleteByKey0(engine, &provider);
    if (result != FWP_E_PROVIDER_NOT_FOUND) check(result);
}

int wmain(int argc, wchar_t** argv) try {
    std::wstring_view verb = argc > 1 ? argv[1] : L"";
    bool preview = verb == L"preview";
    bool unlock = verb == L"recover";
    bool lease = verb == L"lease";
    if (unlock ? argc != 2 : (argc < 3 || (!preview && !lease && verb != L"lock"))) {
        fwprintf(stderr, L"ProxyDockGuard preview|lock|lease ABSOLUTE_EXE... or recover\n");
        return 2;
    }
    Engine engine;
    NET_LUID tun{};
    FWPM_SESSION0 session{};
    if (lease) {
        tun = tunnel();
        session.flags = FWPM_SESSION_FLAG_DYNAMIC;
    }
    if (!preview) {
        check(FwpmEngineOpen0(nullptr, RPC_C_AUTHN_WINNT, nullptr, &session, &engine.handle));
        check(FwpmTransactionBegin0(engine.handle, 0));
        engine.pending = true;
    }
    if (unlock) recover(engine.handle);
    else {
        if (!preview && !lease) {
            FWPM_PROVIDER0 entry{};
            entry.providerKey = provider;
            entry.displayData.name = name;
            entry.flags = FWPM_PROVIDER_FLAG_PERSISTENT;
            // Refuse to replace a previously armed session.
            check(FwpmProviderAdd0(engine.handle, &entry, nullptr));
            FWPM_SUBLAYER0 layer{};
            layer.subLayerKey = sublayer;
            layer.displayData.name = name;
            layer.providerKey = &provider;
            layer.flags = FWPM_SUBLAYER_FLAG_PERSISTENT;
            layer.weight = 0x4000;
            check(FwpmSubLayerAdd0(engine.handle, &layer, nullptr));
        }
        for (int i = 2; i < argc; ++i) install(engine.handle, argv[i], preview, lease ? &tun : nullptr);
    }
    if (!preview) {
        check(FwpmTransactionCommit0(engine.handle));
        engine.pending = false;
        puts("Committed");
        fflush(stdout);
        if (lease) {
            // Closing this process drops only the dynamic exceptions.
            do { Sleep(250); } while (tunnel().Value == tun.Value);
            return 1;
        }
    }
    return 0;
} catch (DWORD error) {
    fprintf(stderr, "WFP/Win32 error 0x%08lx\n", error);
    return 1;
} catch (const std::exception& error) {
    fprintf(stderr, "%s\n", error.what());
    return 1;
}
