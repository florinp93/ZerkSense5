#include <windows.h>
#include <d3d11.h>
#include <d3d12.h>
#include <dxgi1_4.h>

#include "MinHook.h"
#include "backends/imgui_impl_dx11.h"
#include "backends/imgui_impl_dx12.h"
#include "common.h"
#include "imgui.h"

namespace {

using PresentFn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT);
using Present1Fn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain1*, UINT, UINT, const DXGI_PRESENT_PARAMETERS*);
using ResizeBuffersFn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT, UINT, DXGI_FORMAT, UINT);
using ExecuteFn = void(STDMETHODCALLTYPE*)(ID3D12CommandQueue*, UINT, ID3D12CommandList* const*);
using CreateDevice12Fn = HRESULT(WINAPI*)(IUnknown*, D3D_FEATURE_LEVEL, REFIID, void**);

constexpr UINT MaxBuffers = 8;
constexpr UINT SrvSlots = 64;

PresentFn g_present = nullptr;
Present1Fn g_present1 = nullptr;
ResizeBuffersFn g_resize = nullptr;
ExecuteFn g_execute = nullptr;
ID3D12CommandQueue* volatile g_lastDirect = nullptr;
thread_local bool t_inside = false;

enum class Api { None, Dx11, Dx12 };
Api g_api = Api::None;
IDXGISwapChain* g_swapChain = nullptr;

ID3D11Device* g_device11 = nullptr;
ID3D11DeviceContext* g_context11 = nullptr;
ID3D11RenderTargetView* g_target11 = nullptr;

struct Frame12 {
    ID3D12CommandAllocator* allocator = nullptr;
    ID3D12Resource* buffer = nullptr;
    D3D12_CPU_DESCRIPTOR_HANDLE rtv{};
    UINT64 fence = 0;
};

ID3D12Device* g_device12 = nullptr;
ID3D12CommandQueue* g_queue12 = nullptr;
ID3D12GraphicsCommandList* g_list12 = nullptr;
ID3D12DescriptorHeap* g_rtvHeap = nullptr;
ID3D12DescriptorHeap* g_srvHeap = nullptr;
ID3D12Fence* g_fence12 = nullptr;
HANDLE g_fenceEvent = nullptr;
UINT64 g_fenceValue = 0;
Frame12 g_frames[MaxBuffers];
UINT g_bufferCount = 0;
UINT g_rtvStride = 0;
UINT g_srvStride = 0;
bool g_srvUsed[SrvSlots]{};

DXGI_FORMAT ViewFormat(DXGI_FORMAT format)
{
    switch (format) {
    case DXGI_FORMAT_R8G8B8A8_TYPELESS: return DXGI_FORMAT_R8G8B8A8_UNORM;
    case DXGI_FORMAT_B8G8R8A8_TYPELESS: return DXGI_FORMAT_B8G8R8A8_UNORM;
    case DXGI_FORMAT_R10G10B10A2_TYPELESS: return DXGI_FORMAT_R10G10B10A2_UNORM;
    case DXGI_FORMAT_R16G16B16A16_TYPELESS: return DXGI_FORMAT_R16G16B16A16_FLOAT;
    default: return format;
    }
}

bool InitDx11(IDXGISwapChain* swapChain)
{
    if (FAILED(swapChain->GetDevice(__uuidof(ID3D11Device), reinterpret_cast<void**>(&g_device11)))) return false;
    g_device11->GetImmediateContext(&g_context11);
    zerk::InitImGui();
    if (!ImGui_ImplDX11_Init(g_device11, g_context11)) {
        zerk::Fail(zerk::DllState::Failed);
        return false;
    }
    g_api = Api::Dx11;
    zerk::SetApi(zerk::DrawApi::Dx11);
    return true;
}

void ReleaseDx11Target()
{
    if (g_target11) {
        g_target11->Release();
        g_target11 = nullptr;
    }
}

void DrawDx11()
{
    ID3D11Texture2D* buffer = nullptr;
    if (FAILED(g_swapChain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&buffer)))) return;
    D3D11_TEXTURE2D_DESC desc{};
    buffer->GetDesc(&desc);
    if (!g_target11) {
        D3D11_RENDER_TARGET_VIEW_DESC view{};
        view.Format = ViewFormat(desc.Format);
        view.ViewDimension = desc.SampleDesc.Count > 1 ? D3D11_RTV_DIMENSION_TEXTURE2DMS : D3D11_RTV_DIMENSION_TEXTURE2D;
        g_device11->CreateRenderTargetView(buffer, &view, &g_target11);
    }
    buffer->Release();
    if (!g_target11) return;

    float width = static_cast<float>(desc.Width), height = static_cast<float>(desc.Height);
    zerk::BeginFrame(width, height);
    ImGui_ImplDX11_NewFrame();
    ImGui::NewFrame();
    zerk::BuildFrame(width, height);
    ImGui::Render();

    ID3D11RenderTargetView* saved[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]{};
    ID3D11DepthStencilView* savedDepth = nullptr;
    g_context11->OMGetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT, saved, &savedDepth);
    g_context11->OMSetRenderTargets(1, &g_target11, nullptr);
    ImGui_ImplDX11_RenderDrawData(ImGui::GetDrawData());
    g_context11->OMSetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT, saved, savedDepth);
    for (ID3D11RenderTargetView* view : saved)
        if (view) view->Release();
    if (savedDepth) savedDepth->Release();
    zerk::CountFrame();
}

void AllocSrv(ImGui_ImplDX12_InitInfo*, D3D12_CPU_DESCRIPTOR_HANDLE* cpu, D3D12_GPU_DESCRIPTOR_HANDLE* gpu)
{
    for (UINT i = 0; i < SrvSlots; ++i) {
        if (g_srvUsed[i]) continue;
        g_srvUsed[i] = true;
        cpu->ptr = g_srvHeap->GetCPUDescriptorHandleForHeapStart().ptr + static_cast<SIZE_T>(i) * g_srvStride;
        gpu->ptr = g_srvHeap->GetGPUDescriptorHandleForHeapStart().ptr + static_cast<UINT64>(i) * g_srvStride;
        return;
    }
    cpu->ptr = 0;
    gpu->ptr = 0;
}

void FreeSrv(ImGui_ImplDX12_InitInfo*, D3D12_CPU_DESCRIPTOR_HANDLE cpu, D3D12_GPU_DESCRIPTOR_HANDLE)
{
    SIZE_T start = g_srvHeap->GetCPUDescriptorHandleForHeapStart().ptr;
    if (cpu.ptr < start) return;
    UINT index = static_cast<UINT>((cpu.ptr - start) / g_srvStride);
    if (index < SrvSlots) g_srvUsed[index] = false;
}

void WaitIdle12()
{
    if (!g_queue12 || !g_fence12) return;
    UINT64 value = ++g_fenceValue;
    if (FAILED(g_queue12->Signal(g_fence12, value))) return;
    if (g_fence12->GetCompletedValue() < value && SUCCEEDED(g_fence12->SetEventOnCompletion(value, g_fenceEvent))) WaitForSingleObject(g_fenceEvent, 2000);
}

void ReleaseDx12Buffers()
{
    WaitIdle12();
    for (Frame12& frame : g_frames) {
        if (frame.buffer) {
            frame.buffer->Release();
            frame.buffer = nullptr;
        }
    }
}

bool SameObject(IUnknown* a, IUnknown* b)
{
    IUnknown* ua = nullptr;
    IUnknown* ub = nullptr;
    bool same = SUCCEEDED(a->QueryInterface(__uuidof(IUnknown), reinterpret_cast<void**>(&ua))) &&
                SUCCEEDED(b->QueryInterface(__uuidof(IUnknown), reinterpret_cast<void**>(&ub))) && ua == ub;
    if (ua) ua->Release();
    if (ub) ub->Release();
    return same;
}

bool InitDx12(IDXGISwapChain* swapChain, ID3D12Device* swapDevice)
{
    ID3D12CommandQueue* queue = g_lastDirect;
    if (!queue) return false;
    if (FAILED(queue->GetDevice(__uuidof(ID3D12Device), reinterpret_cast<void**>(&g_device12)))) return false;
    if (!SameObject(g_device12, swapDevice)) {
        g_device12->Release();
        g_device12 = nullptr;
        return false;
    }
    queue->AddRef();
    g_queue12 = queue;
    DXGI_SWAP_CHAIN_DESC desc{};
    swapChain->GetDesc(&desc);
    g_bufferCount = desc.BufferCount < MaxBuffers ? desc.BufferCount : MaxBuffers;

    D3D12_DESCRIPTOR_HEAP_DESC rtvDesc{ D3D12_DESCRIPTOR_HEAP_TYPE_RTV, MaxBuffers, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0 };
    D3D12_DESCRIPTOR_HEAP_DESC srvDesc{ D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, SrvSlots, D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE, 0 };
    if (FAILED(g_device12->CreateDescriptorHeap(&rtvDesc, __uuidof(ID3D12DescriptorHeap), reinterpret_cast<void**>(&g_rtvHeap))) ||
        FAILED(g_device12->CreateDescriptorHeap(&srvDesc, __uuidof(ID3D12DescriptorHeap), reinterpret_cast<void**>(&g_srvHeap))) ||
        FAILED(g_device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, __uuidof(ID3D12Fence), reinterpret_cast<void**>(&g_fence12)))) {
        zerk::Fail(zerk::DllState::Failed);
        return false;
    }
    g_rtvStride = g_device12->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    g_srvStride = g_device12->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
    g_fenceEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    for (UINT i = 0; i < MaxBuffers; ++i) {
        g_frames[i].rtv.ptr = g_rtvHeap->GetCPUDescriptorHandleForHeapStart().ptr + static_cast<SIZE_T>(i) * g_rtvStride;
        if (FAILED(g_device12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, __uuidof(ID3D12CommandAllocator), reinterpret_cast<void**>(&g_frames[i].allocator)))) {
            zerk::Fail(zerk::DllState::Failed);
            return false;
        }
    }
    if (FAILED(g_device12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, g_frames[0].allocator, nullptr, __uuidof(ID3D12GraphicsCommandList),
                                             reinterpret_cast<void**>(&g_list12)))) {
        zerk::Fail(zerk::DllState::Failed);
        return false;
    }
    g_list12->Close();

    zerk::InitImGui();
    ImGui_ImplDX12_InitInfo info;
    info.Device = g_device12;
    info.CommandQueue = g_queue12;
    info.NumFramesInFlight = static_cast<int>(g_bufferCount);
    info.RTVFormat = ViewFormat(desc.BufferDesc.Format);
    info.DSVFormat = DXGI_FORMAT_UNKNOWN;
    info.SrvDescriptorHeap = g_srvHeap;
    info.SrvDescriptorAllocFn = AllocSrv;
    info.SrvDescriptorFreeFn = FreeSrv;
    if (!ImGui_ImplDX12_Init(&info)) {
        zerk::Fail(zerk::DllState::Failed);
        return false;
    }
    g_api = Api::Dx12;
    zerk::SetApi(zerk::DrawApi::Dx12);
    return true;
}

void DrawDx12()
{
    IDXGISwapChain3* swapChain3 = nullptr;
    if (FAILED(g_swapChain->QueryInterface(__uuidof(IDXGISwapChain3), reinterpret_cast<void**>(&swapChain3)))) return;
    UINT index = swapChain3->GetCurrentBackBufferIndex();
    swapChain3->Release();
    if (index >= g_bufferCount) return;
    Frame12& frame = g_frames[index];
    if (!frame.buffer) {
        if (FAILED(g_swapChain->GetBuffer(index, __uuidof(ID3D12Resource), reinterpret_cast<void**>(&frame.buffer)))) return;
        D3D12_RESOURCE_DESC created = frame.buffer->GetDesc();
        D3D12_RENDER_TARGET_VIEW_DESC view{};
        view.Format = ViewFormat(created.Format);
        view.ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2D;
        g_device12->CreateRenderTargetView(frame.buffer, &view, frame.rtv);
    }
    D3D12_RESOURCE_DESC bufferDesc = frame.buffer->GetDesc();
    if (g_fence12->GetCompletedValue() < frame.fence && SUCCEEDED(g_fence12->SetEventOnCompletion(frame.fence, g_fenceEvent)))
        WaitForSingleObject(g_fenceEvent, 1000);

    float width = static_cast<float>(bufferDesc.Width), height = static_cast<float>(bufferDesc.Height);
    zerk::BeginFrame(width, height);
    ImGui_ImplDX12_NewFrame();
    ImGui::NewFrame();
    zerk::BuildFrame(width, height);
    ImGui::Render();

    frame.allocator->Reset();
    g_list12->Reset(frame.allocator, nullptr);
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    barrier.Transition.pResource = frame.buffer;
    barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
    barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_PRESENT;
    barrier.Transition.StateAfter = D3D12_RESOURCE_STATE_RENDER_TARGET;
    g_list12->ResourceBarrier(1, &barrier);
    g_list12->OMSetRenderTargets(1, &frame.rtv, FALSE, nullptr);
    g_list12->SetDescriptorHeaps(1, &g_srvHeap);
    ImGui_ImplDX12_RenderDrawData(ImGui::GetDrawData(), g_list12);
    barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_RENDER_TARGET;
    barrier.Transition.StateAfter = D3D12_RESOURCE_STATE_PRESENT;
    g_list12->ResourceBarrier(1, &barrier);
    g_list12->Close();
    ID3D12CommandList* lists[] = { g_list12 };
    g_queue12->ExecuteCommandLists(1, lists);
    frame.fence = ++g_fenceValue;
    g_queue12->Signal(g_fence12, frame.fence);
    zerk::CountFrame();
}

void Draw(IDXGISwapChain* swapChain)
{
    if (zerk::Failed()) return;
    if (g_api == Api::None) {
        DXGI_SWAP_CHAIN_DESC desc{};
        if (FAILED(swapChain->GetDesc(&desc)) || !desc.OutputWindow || desc.BufferDesc.Width < 640 || desc.BufferDesc.Height < 360) return;
        ID3D12Device* device12 = nullptr;
        if (SUCCEEDED(swapChain->GetDevice(__uuidof(ID3D12Device), reinterpret_cast<void**>(&device12)))) {
            bool ready = g_execute && InitDx12(swapChain, device12);
            device12->Release();
            if (!g_execute) zerk::Fail(zerk::DllState::Unsupported);
            if (!ready) return;
        } else if (!InitDx11(swapChain)) {
            if (!zerk::Failed()) zerk::Fail(zerk::DllState::Unsupported);
            return;
        }
        if (zerk::Failed()) return;
        g_swapChain = swapChain;
        zerk::SetState(zerk::DllState::Drawing);
    }
    if (swapChain != g_swapChain || !zerk::ShouldDraw()) return;
    if (g_api == Api::Dx11) DrawDx11();
    else DrawDx12();
}

void SafeDraw(IDXGISwapChain* swapChain)
{
    __try {
        Draw(swapChain);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        zerk::Fail(zerk::DllState::Failed);
    }
}

void SafeRelease(IDXGISwapChain* swapChain)
{
    __try {
        if (swapChain != g_swapChain) return;
        if (g_api == Api::Dx11) ReleaseDx11Target();
        else if (g_api == Api::Dx12) ReleaseDx12Buffers();
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        zerk::Fail(zerk::DllState::Failed);
    }
}

HRESULT STDMETHODCALLTYPE PresentHook(IDXGISwapChain* swapChain, UINT sync, UINT flags)
{
    if (t_inside || (flags & DXGI_PRESENT_TEST)) return g_present(swapChain, sync, flags);
    t_inside = true;
    SafeDraw(swapChain);
    HRESULT result = g_present(swapChain, sync, flags);
    t_inside = false;
    return result;
}

HRESULT STDMETHODCALLTYPE Present1Hook(IDXGISwapChain1* swapChain, UINT sync, UINT flags, const DXGI_PRESENT_PARAMETERS* parameters)
{
    if (t_inside || (flags & DXGI_PRESENT_TEST)) return g_present1(swapChain, sync, flags, parameters);
    t_inside = true;
    SafeDraw(swapChain);
    HRESULT result = g_present1(swapChain, sync, flags, parameters);
    t_inside = false;
    return result;
}

HRESULT STDMETHODCALLTYPE ResizeBuffersHook(IDXGISwapChain* swapChain, UINT count, UINT width, UINT height, DXGI_FORMAT format, UINT flags)
{
    SafeRelease(swapChain);
    HRESULT result = g_resize(swapChain, count, width, height, format, flags);
    if (SUCCEEDED(result) && swapChain == g_swapChain && g_api == Api::Dx12 && count != 0) g_bufferCount = count < MaxBuffers ? count : MaxBuffers;
    return result;
}

void STDMETHODCALLTYPE ExecuteHook(ID3D12CommandQueue* queue, UINT count, ID3D12CommandList* const* lists)
{
    if (!g_queue12 && queue->GetDesc().Type == D3D12_COMMAND_LIST_TYPE_DIRECT) g_lastDirect = queue;
    g_execute(queue, count, lists);
}

void* FindExecuteCommandLists()
{
    HMODULE d3d12 = GetModuleHandleW(L"d3d12.dll");
    if (!d3d12) return nullptr;
    auto create = reinterpret_cast<CreateDevice12Fn>(GetProcAddress(d3d12, "D3D12CreateDevice"));
    if (!create) return nullptr;
    IDXGIFactory4* factory = nullptr;
    IDXGIAdapter* warp = nullptr;
    if (SUCCEEDED(CreateDXGIFactory1(__uuidof(IDXGIFactory4), reinterpret_cast<void**>(&factory))))
        factory->EnumWarpAdapter(__uuidof(IDXGIAdapter), reinterpret_cast<void**>(&warp));
    ID3D12Device* device = nullptr;
    void* target = nullptr;
    if (SUCCEEDED(create(warp, D3D_FEATURE_LEVEL_11_0, __uuidof(ID3D12Device), reinterpret_cast<void**>(&device)))) {
        D3D12_COMMAND_QUEUE_DESC desc{ D3D12_COMMAND_LIST_TYPE_DIRECT };
        ID3D12CommandQueue* queue = nullptr;
        if (SUCCEEDED(device->CreateCommandQueue(&desc, __uuidof(ID3D12CommandQueue), reinterpret_cast<void**>(&queue)))) {
            target = (*reinterpret_cast<void***>(queue))[10];
            queue->Release();
        }
        device->Release();
    }
    if (warp) warp->Release();
    if (factory) factory->Release();
    return target;
}

bool FindSwapChainVtable(void**& vtable, void**& vtable1)
{
    WNDCLASSEXW wc{ sizeof(wc) };
    wc.lpfnWndProc = DefWindowProcW;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"ZerkSense5OverlayProbe";
    RegisterClassExW(&wc);
    HWND window = CreateWindowExW(0, wc.lpszClassName, L"", WS_OVERLAPPED, 0, 0, 64, 64, nullptr, nullptr, wc.hInstance, nullptr);
    if (!window) return false;
    DXGI_SWAP_CHAIN_DESC desc{};
    desc.BufferCount = 1;
    desc.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc.OutputWindow = window;
    desc.SampleDesc.Count = 1;
    desc.Windowed = TRUE;
    desc.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
    IDXGISwapChain* swapChain = nullptr;
    ID3D11Device* device = nullptr;
    ID3D11DeviceContext* context = nullptr;
    HRESULT hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &desc, &swapChain, &device, nullptr, &context);
    bool found = SUCCEEDED(hr);
    if (found) {
        vtable = *reinterpret_cast<void***>(swapChain);
        IDXGISwapChain1* swapChain1 = nullptr;
        vtable1 = SUCCEEDED(swapChain->QueryInterface(__uuidof(IDXGISwapChain1), reinterpret_cast<void**>(&swapChain1))) ? *reinterpret_cast<void***>(swapChain1) : nullptr;
        if (swapChain1) swapChain1->Release();
        swapChain->Release();
        device->Release();
        context->Release();
    }
    DestroyWindow(window);
    UnregisterClassW(wc.lpszClassName, wc.hInstance);
    return found;
}

DWORD WINAPI Start(LPVOID)
{
    if (!zerk::OpenShared()) return 0;
    void** vtable = nullptr;
    void** vtable1 = nullptr;
    if (MH_Initialize() != MH_OK || !FindSwapChainVtable(vtable, vtable1)) {
        zerk::Fail(zerk::DllState::Failed);
        return 0;
    }
    bool hooked = MH_CreateHook(vtable[8], reinterpret_cast<void*>(&PresentHook), reinterpret_cast<void**>(&g_present)) == MH_OK &&
                  MH_CreateHook(vtable[13], reinterpret_cast<void*>(&ResizeBuffersHook), reinterpret_cast<void**>(&g_resize)) == MH_OK;
    if (hooked && vtable1 && vtable1[22] != vtable[8])
        MH_CreateHook(vtable1[22], reinterpret_cast<void*>(&Present1Hook), reinterpret_cast<void**>(&g_present1));
    if (hooked)
        if (void* execute = FindExecuteCommandLists())
            if (MH_CreateHook(execute, reinterpret_cast<void*>(&ExecuteHook), reinterpret_cast<void**>(&g_execute)) != MH_OK) g_execute = nullptr;
    if (!hooked || MH_EnableHook(MH_ALL_HOOKS) != MH_OK) {
        zerk::Fail(zerk::DllState::Failed);
        return 0;
    }
    zerk::SetState(zerk::DllState::Hooked);
    return 0;
}

}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(module);
        if (HANDLE thread = CreateThread(nullptr, 0, Start, nullptr, 0, nullptr)) CloseHandle(thread);
    }
    return TRUE;
}
