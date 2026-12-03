#include <windows.h>

#include <atomic>
#include <cfloat>
#include <cstdio>
#include <cstring>
#include <utility>

#include "MinHook.h"
#include "common.h"
#include "imgui.h"

namespace zerk {

namespace {

constexpr uint64_t StaleMs = 3000;
constexpr float Inset = 20.0f;
constexpr float BasePadding = 12.0f;
constexpr float BaseFps = 34.0f;
constexpr float BaseText = 17.0f;
constexpr float BaseGraphHeight = 44.0f;
constexpr float BaseWidth = 230.0f;
constexpr float MenuWidth = 540.0f;
constexpr int PadHooks = 10;

HANDLE g_mapping = nullptr;
Shared* g_shared = nullptr;
Shared g_copy{};
ImFont* g_font = nullptr;
std::atomic<bool> g_failed = false;
LARGE_INTEGER g_frequency{};
LARGE_INTEGER g_last{};

using XInputStateFn = DWORD(WINAPI*)(DWORD, void*);
XInputStateFn g_padOriginal[PadHooks]{};
void* g_padTargets[PadHooks]{};
int g_padCount = 0;
bool g_minhookReady = false;

struct PadState {
    DWORD packet;
    WORD buttons;
    BYTE leftTrigger;
    BYTE rightTrigger;
    SHORT lx, ly, rx, ry;
};

bool Blocking()
{
    return g_shared && g_shared->menuVisible && GetTickCount64() - g_shared->heartbeat <= StaleMs;
}

template <int N>
DWORD WINAPI PadHook(DWORD user, void* state)
{
    DWORD result = g_padOriginal[N](user, state);
    if (result == ERROR_SUCCESS && state && Blocking()) {
        auto* pad = static_cast<PadState*>(state);
        DWORD packet = pad->packet;
        std::memset(&pad->buttons, 0, sizeof(PadState) - sizeof(DWORD));
        pad->packet = packet;
    }
    return result;
}

template <int... N>
constexpr XInputStateFn PadHookAt(int index, std::integer_sequence<int, N...>)
{
    constexpr XInputStateFn hooks[] = { &PadHook<N>... };
    return hooks[index];
}

void HookPad(void* target)
{
    if (!target || g_padCount >= PadHooks) return;
    for (int i = 0; i < g_padCount; ++i)
        if (g_padTargets[i] == target) return;
    int index = g_padCount;
    XInputStateFn hook = PadHookAt(index, std::make_integer_sequence<int, PadHooks>{});
    if (MH_CreateHook(target, reinterpret_cast<void*>(hook), reinterpret_cast<void**>(&g_padOriginal[index])) != MH_OK) return;
    if (MH_EnableHook(target) != MH_OK) {
        MH_RemoveHook(target);
        return;
    }
    g_padTargets[index] = target;
    g_padCount = index + 1;
}

void HookPads()
{
    if (!g_minhookReady) {
        MH_STATUS status = MH_Initialize();
        g_minhookReady = status == MH_OK || status == MH_ERROR_ALREADY_INITIALIZED;
        if (!g_minhookReady) return;
    }
    const wchar_t* modules[] = { L"xinput1_4.dll", L"xinput1_3.dll", L"xinput9_1_0.dll", L"xinput1_2.dll", L"xinput1_1.dll" };
    for (const wchar_t* name : modules) {
        HMODULE module = GetModuleHandleW(name);
        if (!module) continue;
        HookPad(reinterpret_cast<void*>(GetProcAddress(module, "XInputGetState")));
        HookPad(reinterpret_cast<void*>(GetProcAddress(module, reinterpret_cast<LPCSTR>(100))));
    }
}

bool ReadShared()
{
    for (int attempt = 0; attempt < 4; ++attempt) {
        uint32_t before = g_shared->sequence;
        if (before & 1) continue;
        std::atomic_thread_fence(std::memory_order_acquire);
        std::memcpy(&g_copy, const_cast<const Shared*>(g_shared), sizeof(Shared));
        std::atomic_thread_fence(std::memory_order_acquire);
        if (g_shared->sequence != before) continue;
        g_copy.fps[sizeof(g_copy.fps) - 1] = 0;
        g_copy.menuTitle[sizeof(g_copy.menuTitle) - 1] = 0;
        g_copy.menuSubtitle[sizeof(g_copy.menuSubtitle) - 1] = 0;
        g_copy.menuHint[sizeof(g_copy.menuHint) - 1] = 0;
        return g_copy.magic == SharedMagic && g_copy.version == SharedVersion;
    }
    return false;
}

ImU32 Colour(uint32_t argb, float alpha)
{
    return IM_COL32((argb >> 16) & 0xFF, (argb >> 8) & 0xFF, argb & 0xFF, static_cast<int>(alpha * 255.0f));
}

void DrawGraph(float width, float height, float scale)
{
    if (g_copy.graphCount < 2) return;
    ImDrawList* list = ImGui::GetWindowDrawList();
    ImVec2 origin = ImGui::GetCursorScreenPos();
    uint32_t count = g_copy.graphCount > MaxGraph ? MaxGraph : g_copy.graphCount;
    float top = 1.0f;
    for (uint32_t i = 0; i < count; ++i) top = g_copy.graph[i] > top ? g_copy.graph[i] : top;
    top *= 1.15f;
    ImVec2 points[MaxGraph];
    for (uint32_t i = 0; i < count; ++i) {
        float x = origin.x + width * static_cast<float>(i) / static_cast<float>(count - 1);
        float y = origin.y + height - height * (g_copy.graph[i] / top);
        points[i] = ImVec2(x, y);
    }
    list->AddLine(ImVec2(origin.x, origin.y + height), ImVec2(origin.x + width, origin.y + height), IM_COL32(255, 255, 255, 40), scale);
    list->AddPolyline(points, static_cast<int>(count), Colour(g_copy.accent, 1.0f), ImDrawFlags_None, 1.5f * scale);
    ImGui::Dummy(ImVec2(width, height));
}

void Text(const char* text, size_t capacity)
{
    ImGui::TextUnformatted(text, text + strnlen(text, capacity));
}

float Scale(float height, float factor)
{
    float scale = factor * (height / 1080.0f);
    return scale < 0.5f ? 0.5f : scale;
}

void DrawPerformance(float width, float height)
{
    float scale = Scale(height, g_copy.scale);
    bool right = g_copy.position == 1 || g_copy.position == 3;
    bool lower = g_copy.position == 2 || g_copy.position == 3;
    float inset = Inset * scale;
    float menuEdge = g_copy.menuVisible && right ? Scale(height, 1.0f) * MenuWidth : 0.0f;
    ImVec2 anchor(right ? width - inset - menuEdge : inset, lower ? height - inset : inset);
    ImGui::SetNextWindowPos(anchor, ImGuiCond_Always, ImVec2(right ? 1.0f : 0.0f, lower ? 1.0f : 0.0f));
    ImGui::SetNextWindowBgAlpha(g_copy.background);
    ImGui::PushStyleColor(ImGuiCol_WindowBg, IM_COL32(14, 15, 18, 255));
    ImGui::PushStyleColor(ImGuiCol_Border, IM_COL32(255, 255, 255, g_copy.background < 0.2f ? 0 : 31));
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(BasePadding * scale, BasePadding * scale * 0.8f));
    ImGui::PushStyleVar(ImGuiStyleVar_ItemSpacing, ImVec2(10.0f * scale, 2.0f * scale));
    ImGui::PushStyleVar(ImGuiStyleVar_WindowRounding, 8.0f * scale);
    constexpr ImGuiWindowFlags flags = ImGuiWindowFlags_NoDecoration | ImGuiWindowFlags_NoInputs | ImGuiWindowFlags_AlwaysAutoResize |
                                       ImGuiWindowFlags_NoSavedSettings | ImGuiWindowFlags_NoFocusOnAppearing | ImGuiWindowFlags_NoNav;
    ImGui::Begin("Zerk Sense 5", nullptr, flags);

    const ImU32 dim = IM_COL32(170, 178, 190, 255);
    const ImU32 text = IM_COL32(242, 244, 248, 255);
    float top = ImGui::GetCursorPosY();
    ImGui::PushFont(g_font, BaseFps * scale);
    ImGui::TextUnformatted(g_copy.fps);
    float fpsHeight = ImGui::GetFontSize();
    ImGui::PopFont();
    ImGui::SameLine(0.0f, 6.0f * scale);
    ImGui::PushFont(g_font, BaseText * scale);
    ImGui::SetCursorPosY(top + (fpsHeight - ImGui::GetFontSize()) * 0.82f);
    ImGui::PushStyleColor(ImGuiCol_Text, dim);
    ImGui::TextUnformatted("FPS");
    ImGui::PopStyleColor();
    if (g_copy.vertical) ImGui::SetCursorPosY(top + fpsHeight + 2.0f * scale);

    uint32_t rows = g_copy.rowCount > MaxRows ? MaxRows : g_copy.rowCount;
    if (g_copy.vertical) {
        if (rows > 0 && ImGui::BeginTable("rows", 2, ImGuiTableFlags_SizingFixedFit)) {
            ImGui::TableSetupColumn("label", ImGuiTableColumnFlags_WidthFixed);
            ImGui::TableSetupColumn("value", ImGuiTableColumnFlags_WidthStretch);
            for (uint32_t i = 0; i < rows; ++i) {
                const Row& row = g_copy.rows[i];
                ImGui::TableNextRow();
                ImGui::TableNextColumn();
                ImGui::PushStyleColor(ImGuiCol_Text, dim);
                Text(row.label, sizeof(row.label));
                ImGui::PopStyleColor();
                ImGui::TableNextColumn();
                ImGui::PushStyleColor(ImGuiCol_Text, text);
                Text(row.value, sizeof(row.value));
                ImGui::PopStyleColor();
            }
            ImGui::EndTable();
        }
        DrawGraph(BaseWidth * scale, BaseGraphHeight * scale, scale);
    } else {
        for (uint32_t i = 0; i < rows; ++i) {
            const Row& row = g_copy.rows[i];
            ImGui::SameLine(0.0f, 16.0f * scale);
            ImGui::PushStyleColor(ImGuiCol_Text, dim);
            Text(row.label, sizeof(row.label));
            ImGui::PopStyleColor();
            ImGui::SameLine();
            Text(row.value, sizeof(row.value));
        }
        if (g_copy.graphCount > 1) {
            ImGui::SameLine(0.0f, 16.0f * scale);
            DrawGraph(120.0f * scale, ImGui::GetFrameHeight(), scale);
        }
    }
    ImGui::PopFont();
    ImGui::End();
    ImGui::PopStyleVar(3);
    ImGui::PopStyleColor(2);
}

void DrawMenu(float width, float height)
{
    float scale = Scale(height, 1.0f);
    float panel = MenuWidth * scale;
    float pad = 40.0f * scale;
    ImGui::SetNextWindowPos(ImVec2(width - panel, 0.0f), ImGuiCond_Always);
    ImGui::SetNextWindowSize(ImVec2(panel, height), ImGuiCond_Always);
    ImGui::PushStyleColor(ImGuiCol_WindowBg, IM_COL32(18, 24, 35, 247));
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0.0f, 0.0f));
    ImGui::PushStyleVar(ImGuiStyleVar_WindowRounding, 0.0f);
    ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize, 0.0f);
    constexpr ImGuiWindowFlags flags = ImGuiWindowFlags_NoDecoration | ImGuiWindowFlags_NoInputs | ImGuiWindowFlags_NoSavedSettings |
                                       ImGuiWindowFlags_NoFocusOnAppearing | ImGuiWindowFlags_NoNav | ImGuiWindowFlags_NoScrollbar;
    ImGui::Begin("Couch Mode", nullptr, flags);
    ImDrawList* list = ImGui::GetWindowDrawList();
    const ImU32 text = IM_COL32(242, 244, 248, 255);
    const ImU32 dim = IM_COL32(152, 164, 183, 255);
    const ImU32 dark = IM_COL32(9, 12, 18, 255);
    const ImU32 danger = IM_COL32(231, 122, 128, 255);
    float left = width - panel + pad;
    float right = width - pad;
    float y = 52.0f * scale;

    list->AddText(g_font, 15.0f * scale, ImVec2(left, y), dim, "PLAYING NOW");
    y += 24.0f * scale;
    list->PushClipRect(ImVec2(left, 0.0f), ImVec2(right, height), true);
    list->AddText(g_font, 30.0f * scale, ImVec2(left, y), text, g_copy.menuTitle);
    y += 40.0f * scale;
    if (g_copy.menuSubtitle[0]) {
        list->AddText(g_font, 17.0f * scale, ImVec2(left, y), dim, g_copy.menuSubtitle);
        y += 26.0f * scale;
    }
    list->PopClipRect();
    y += 22.0f * scale;

    uint32_t count = g_copy.menuCount > MaxMenuItems ? MaxMenuItems : g_copy.menuCount;
    float rowHeight = 58.0f * scale;
    for (uint32_t i = 0; i < count; ++i) {
        MenuItem item = g_copy.menu[i];
        item.label[sizeof(item.label) - 1] = 0;
        item.value[sizeof(item.value) - 1] = 0;
        if (item.flags & MenuHeader) {
            y += 18.0f * scale;
            list->AddText(g_font, 15.0f * scale, ImVec2(left, y), dim, item.label);
            y += 28.0f * scale;
            continue;
        }
        bool selected = i == g_copy.menuSelected;
        ImVec2 from(left - 16.0f * scale, y), to(right + 16.0f * scale, y + rowHeight);
        if (selected) list->AddRectFilled(from, to, text, 10.0f * scale);
        float size = 21.0f * scale;
        float textY = y + (rowHeight - size) * 0.5f;
        ImU32 labelColour = selected ? dark : (item.flags & MenuDanger) ? danger : text;
        list->AddText(g_font, size, ImVec2(left, textY), labelColour, item.label);
        if (item.value[0]) {
            float valueSize = 18.0f * scale;
            ImVec2 extent = g_font->CalcTextSizeA(valueSize, FLT_MAX, 0.0f, item.value);
            list->AddText(g_font, valueSize, ImVec2(right - extent.x, y + (rowHeight - valueSize) * 0.5f), selected ? dark : dim, item.value);
        }
        y += rowHeight + 4.0f * scale;
    }
    if (g_copy.menuHint[0]) list->AddText(g_font, 17.0f * scale, ImVec2(left, height - 64.0f * scale), dim, g_copy.menuHint);
    ImGui::End();
    ImGui::PopStyleVar(3);
    ImGui::PopStyleColor();
}

}

bool OpenShared()
{
    wchar_t name[64];
    swprintf_s(name, L"Local\\ZerkSense5.Overlay.%lu", GetCurrentProcessId());
    g_mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, SharedSize, name);
    if (!g_mapping) return false;
    g_shared = static_cast<Shared*>(MapViewOfFile(g_mapping, FILE_MAP_ALL_ACCESS, 0, 0, SharedSize));
    return g_shared != nullptr;
}

void SetState(DllState state)
{
    if (g_shared) g_shared->dllState = static_cast<uint32_t>(state);
}

void SetApi(DrawApi api)
{
    if (g_shared) g_shared->dllApi = static_cast<uint32_t>(api);
}

bool Failed()
{
    return g_failed || !g_shared;
}

void Fail(DllState state)
{
    g_failed = true;
    SetState(state);
}

void InitImGui()
{
    IMGUI_CHECKVERSION();
    ImGui::CreateContext();
    ImGuiIO& io = ImGui::GetIO();
    io.IniFilename = nullptr;
    io.LogFilename = nullptr;
    io.ConfigFlags |= ImGuiConfigFlags_NoMouseCursorChange | ImGuiConfigFlags_NoMouse | ImGuiConfigFlags_NoKeyboard;
    wchar_t fonts[MAX_PATH];
    char path[MAX_PATH * 3];
    if (GetWindowsDirectoryW(fonts, MAX_PATH) && wcscat_s(fonts, L"\\Fonts\\segoeui.ttf") == 0 && GetFileAttributesW(fonts) != INVALID_FILE_ATTRIBUTES &&
        WideCharToMultiByte(CP_UTF8, 0, fonts, -1, path, sizeof(path), nullptr, nullptr) > 0)
        g_font = io.Fonts->AddFontFromFileTTF(path);
    if (!g_font) g_font = io.Fonts->AddFontDefault();
    ImGuiStyle& style = ImGui::GetStyle();
    style.WindowBorderSize = 1.0f;
    style.WindowRounding = 8.0f;
    QueryPerformanceFrequency(&g_frequency);
    QueryPerformanceCounter(&g_last);
}

bool ShouldDraw()
{
    if (Failed() || !ReadShared() || GetTickCount64() - g_copy.heartbeat > StaleMs) return false;
    if (g_copy.menuVisible) HookPads();
    return g_copy.visible || g_copy.menuVisible;
}

void BeginFrame(float width, float height)
{
    LARGE_INTEGER now;
    QueryPerformanceCounter(&now);
    ImGuiIO& io = ImGui::GetIO();
    float delta = static_cast<float>(now.QuadPart - g_last.QuadPart) / static_cast<float>(g_frequency.QuadPart);
    io.DeltaTime = delta > 0.0f ? delta : 1.0f / 60.0f;
    g_last = now;
    io.DisplaySize = ImVec2(width, height);
}

void BuildFrame(float width, float height)
{
    if (g_copy.visible) DrawPerformance(width, height);
    if (g_copy.menuVisible) DrawMenu(width, height);
}

void CountFrame()
{
    if (g_shared) g_shared->dllFrames = g_shared->dllFrames + 1;
}

}
