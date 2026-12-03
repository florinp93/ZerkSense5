#pragma once

#include <cstddef>
#include <cstdint>

namespace zerk {

inline constexpr uint32_t SharedMagic = 0x564F535A;
inline constexpr uint32_t SharedVersion = 2;
inline constexpr uint32_t SharedSize = 4096;
inline constexpr uint32_t MaxRows = 12;
inline constexpr uint32_t MaxGraph = 240;
inline constexpr uint32_t MaxMenuItems = 10;

enum class DllState : uint32_t { Loading = 0, Hooked = 1, Drawing = 2, Unsupported = 3, Failed = 4 };
enum class DrawApi : uint32_t { None = 0, Dx11 = 1, Dx12 = 2, Vulkan = 3 };
enum MenuFlags : uint32_t { MenuHeader = 1, MenuDanger = 2 };

#pragma pack(push, 4)
struct Row {
    char label[24];
    char value[40];
};

struct MenuItem {
    char label[40];
    char value[40];
    uint32_t flags;
};

struct Shared {
    uint32_t magic;
    uint32_t version;
    volatile uint32_t sequence;
    uint32_t visible;
    uint32_t position;
    uint32_t vertical;
    float scale;
    float background;
    uint32_t rowCount;
    uint32_t graphCount;
    uint64_t heartbeat;
    volatile uint64_t dllFrames;
    volatile uint32_t dllState;
    uint32_t accent;
    char fps[16];
    Row rows[MaxRows];
    float graph[MaxGraph];
    volatile uint32_t dllApi;
    volatile uint32_t menuVisible;
    uint32_t menuSelected;
    uint32_t menuCount;
    char menuTitle[48];
    char menuSubtitle[64];
    MenuItem menu[MaxMenuItems];
    char menuHint[64];
};
#pragma pack(pop)

static_assert(sizeof(Row) == 64);
static_assert(sizeof(MenuItem) == 84);
static_assert(offsetof(Shared, fps) == 64);
static_assert(offsetof(Shared, rows) == 80);
static_assert(offsetof(Shared, graph) == 848);
static_assert(offsetof(Shared, dllApi) == 1808);
static_assert(offsetof(Shared, menuVisible) == 1812);
static_assert(offsetof(Shared, menuTitle) == 1824);
static_assert(offsetof(Shared, menuSubtitle) == 1872);
static_assert(offsetof(Shared, menu) == 1936);
static_assert(offsetof(Shared, menuHint) == 2776);
static_assert(sizeof(Shared) <= SharedSize);

}
