#include <windows.h>
#include <d3d11.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <vulkan/vulkan.h>

#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cwchar>
#include <vector>

namespace {

HWND g_window = nullptr;
int g_seconds = 20;
int g_shotAt = 0;
const wchar_t* g_shot = nullptr;
ULONGLONG g_start = 0;
bool g_shotTaken = false;

bool SaveWindow(HWND window, const wchar_t* path)
{
    RECT rect{};
    GetClientRect(window, &rect);
    int width = rect.right - rect.left, height = rect.bottom - rect.top;
    HDC screen = GetDC(window);
    HDC memory = CreateCompatibleDC(screen);
    BITMAPINFO info{};
    info.bmiHeader.biSize = sizeof(info.bmiHeader);
    info.bmiHeader.biWidth = width;
    info.bmiHeader.biHeight = height;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    void* bits = nullptr;
    HBITMAP bitmap = CreateDIBSection(memory, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    HGDIOBJ old = SelectObject(memory, bitmap);
    bool ok = PrintWindow(window, memory, PW_CLIENTONLY | PW_RENDERFULLCONTENT) != 0;
    SelectObject(memory, old);
    if (ok) {
        FILE* file = nullptr;
        if (_wfopen_s(&file, path, L"wb") == 0 && file) {
            DWORD size = static_cast<DWORD>(width) * static_cast<DWORD>(height) * 4;
            BITMAPFILEHEADER header{};
            header.bfType = 0x4D42;
            header.bfOffBits = sizeof(BITMAPFILEHEADER) + sizeof(BITMAPINFOHEADER);
            header.bfSize = header.bfOffBits + size;
            fwrite(&header, sizeof(header), 1, file);
            fwrite(&info.bmiHeader, sizeof(info.bmiHeader), 1, file);
            fwrite(bits, size, 1, file);
            fclose(file);
        } else {
            ok = false;
        }
    }
    DeleteObject(bitmap);
    DeleteDC(memory);
    ReleaseDC(window, screen);
    return ok;
}

LRESULT CALLBACK Proc(HWND window, UINT message, WPARAM w, LPARAM l)
{
    if (message == WM_DESTROY) {
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(window, message, w, l);
}

bool Pump()
{
    MSG message{};
    while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
        if (message.message == WM_QUIT) return false;
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }
    return GetTickCount64() - g_start < static_cast<ULONGLONG>(g_seconds) * 1000;
}

void MaybeShoot()
{
    if (g_shot && !g_shotTaken && GetTickCount64() - g_start >= static_cast<ULONGLONG>(g_shotAt) * 1000) {
        g_shotTaken = true;
        std::fwprintf(stdout, SaveWindow(g_window, g_shot) ? L"saved\n" : L"shot failed\n");
        fflush(stdout);
    }
}

float Pulse()
{
    return 0.10f + 0.05f * std::sin(static_cast<float>(GetTickCount64() - g_start) / 1000.0f);
}

int RunDx11()
{
    DXGI_SWAP_CHAIN_DESC desc{};
    desc.BufferCount = 2;
    desc.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc.OutputWindow = g_window;
    desc.SampleDesc.Count = 1;
    desc.Windowed = TRUE;
    desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    IDXGISwapChain* swapChain = nullptr;
    ID3D11Device* device = nullptr;
    ID3D11DeviceContext* context = nullptr;
    if (FAILED(D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &desc, &swapChain, &device, nullptr, &context)))
        return 1;
    ID3D11Texture2D* buffer = nullptr;
    swapChain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&buffer));
    ID3D11RenderTargetView* target = nullptr;
    device->CreateRenderTargetView(buffer, nullptr, &target);
    buffer->Release();
    while (Pump()) {
        const float colour[4] = { Pulse(), 0.22f, 0.32f, 1.0f };
        context->OMSetRenderTargets(1, &target, nullptr);
        context->ClearRenderTargetView(target, colour);
        swapChain->Present(1, 0);
        MaybeShoot();
    }
    target->Release();
    swapChain->Release();
    context->Release();
    device->Release();
    return 0;
}

int RunDx12()
{
    constexpr UINT Buffers = 3;
    ID3D12Device* device = nullptr;
    if (FAILED(D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, __uuidof(ID3D12Device), reinterpret_cast<void**>(&device)))) return 1;
    D3D12_COMMAND_QUEUE_DESC queueDesc{ D3D12_COMMAND_LIST_TYPE_DIRECT };
    ID3D12CommandQueue* queue = nullptr;
    device->CreateCommandQueue(&queueDesc, __uuidof(ID3D12CommandQueue), reinterpret_cast<void**>(&queue));
    IDXGIFactory4* factory = nullptr;
    CreateDXGIFactory1(__uuidof(IDXGIFactory4), reinterpret_cast<void**>(&factory));
    DXGI_SWAP_CHAIN_DESC1 desc{};
    desc.BufferCount = Buffers;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc.SampleDesc.Count = 1;
    desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    IDXGISwapChain1* swapChain1 = nullptr;
    if (FAILED(factory->CreateSwapChainForHwnd(queue, g_window, &desc, nullptr, nullptr, &swapChain1))) return 1;
    IDXGISwapChain3* swapChain = nullptr;
    swapChain1->QueryInterface(__uuidof(IDXGISwapChain3), reinterpret_cast<void**>(&swapChain));
    D3D12_DESCRIPTOR_HEAP_DESC heapDesc{ D3D12_DESCRIPTOR_HEAP_TYPE_RTV, Buffers };
    ID3D12DescriptorHeap* heap = nullptr;
    device->CreateDescriptorHeap(&heapDesc, __uuidof(ID3D12DescriptorHeap), reinterpret_cast<void**>(&heap));
    UINT stride = device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    ID3D12Resource* buffers[Buffers]{};
    ID3D12CommandAllocator* allocators[Buffers]{};
    UINT64 fences[Buffers]{};
    for (UINT i = 0; i < Buffers; ++i) {
        swapChain->GetBuffer(i, __uuidof(ID3D12Resource), reinterpret_cast<void**>(&buffers[i]));
        D3D12_CPU_DESCRIPTOR_HANDLE rtv{ heap->GetCPUDescriptorHandleForHeapStart().ptr + i * stride };
        device->CreateRenderTargetView(buffers[i], nullptr, rtv);
        device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, __uuidof(ID3D12CommandAllocator), reinterpret_cast<void**>(&allocators[i]));
    }
    ID3D12GraphicsCommandList* list = nullptr;
    device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocators[0], nullptr, __uuidof(ID3D12GraphicsCommandList), reinterpret_cast<void**>(&list));
    list->Close();
    ID3D12Fence* fence = nullptr;
    device->CreateFence(0, D3D12_FENCE_FLAG_NONE, __uuidof(ID3D12Fence), reinterpret_cast<void**>(&fence));
    HANDLE event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    UINT64 value = 0;
    while (Pump()) {
        UINT index = swapChain->GetCurrentBackBufferIndex();
        if (fence->GetCompletedValue() < fences[index]) {
            fence->SetEventOnCompletion(fences[index], event);
            WaitForSingleObject(event, INFINITE);
        }
        allocators[index]->Reset();
        list->Reset(allocators[index], nullptr);
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Transition.pResource = buffers[index];
        barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
        barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_PRESENT;
        barrier.Transition.StateAfter = D3D12_RESOURCE_STATE_RENDER_TARGET;
        list->ResourceBarrier(1, &barrier);
        D3D12_CPU_DESCRIPTOR_HANDLE rtv{ heap->GetCPUDescriptorHandleForHeapStart().ptr + index * stride };
        const float colour[4] = { 0.22f, Pulse(), 0.18f, 1.0f };
        list->ClearRenderTargetView(rtv, colour, 0, nullptr);
        barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_RENDER_TARGET;
        barrier.Transition.StateAfter = D3D12_RESOURCE_STATE_PRESENT;
        list->ResourceBarrier(1, &barrier);
        list->Close();
        ID3D12CommandList* lists[] = { list };
        queue->ExecuteCommandLists(1, lists);
        swapChain->Present(1, 0);
        fences[index] = ++value;
        queue->Signal(fence, value);
        MaybeShoot();
    }
    queue->Signal(fence, ++value);
    fence->SetEventOnCompletion(value, event);
    WaitForSingleObject(event, 2000);
    return 0;
}

#define VK(name) auto name = reinterpret_cast<PFN_##name>(gipa(instance, #name))

int RunVulkan()
{
    HMODULE library = LoadLibraryW(L"vulkan-1.dll");
    if (!library) return 1;
    auto gipa = reinterpret_cast<PFN_vkGetInstanceProcAddr>(GetProcAddress(library, "vkGetInstanceProcAddr"));
    VkInstance instance = VK_NULL_HANDLE;
    VK(vkCreateInstance);
    const char* extensions[] = { VK_KHR_SURFACE_EXTENSION_NAME, VK_KHR_WIN32_SURFACE_EXTENSION_NAME };
    VkApplicationInfo app{ VK_STRUCTURE_TYPE_APPLICATION_INFO };
    app.pApplicationName = "Zerk overlay test";
    app.apiVersion = VK_API_VERSION_1_2;
    VkInstanceCreateInfo instanceInfo{ VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO };
    instanceInfo.pApplicationInfo = &app;
    instanceInfo.enabledExtensionCount = 2;
    instanceInfo.ppEnabledExtensionNames = extensions;
    if (vkCreateInstance(&instanceInfo, nullptr, &instance) != VK_SUCCESS) return 1;
    VK(vkEnumeratePhysicalDevices);
    VK(vkGetPhysicalDeviceQueueFamilyProperties);
    VK(vkCreateWin32SurfaceKHR);
    VK(vkGetPhysicalDeviceSurfaceSupportKHR);
    VK(vkGetPhysicalDeviceSurfaceCapabilitiesKHR);
    VK(vkGetPhysicalDeviceSurfaceFormatsKHR);
    VK(vkCreateDevice);
    VK(vkGetDeviceProcAddr);
    VkWin32SurfaceCreateInfoKHR surfaceInfo{ VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR };
    surfaceInfo.hinstance = GetModuleHandleW(nullptr);
    surfaceInfo.hwnd = g_window;
    VkSurfaceKHR surface = VK_NULL_HANDLE;
    if (vkCreateWin32SurfaceKHR(instance, &surfaceInfo, nullptr, &surface) != VK_SUCCESS) return 1;
    uint32_t count = 0;
    vkEnumeratePhysicalDevices(instance, &count, nullptr);
    std::vector<VkPhysicalDevice> physicals(count);
    vkEnumeratePhysicalDevices(instance, &count, physicals.data());
    VkPhysicalDevice physical = VK_NULL_HANDLE;
    uint32_t family = UINT32_MAX;
    for (VkPhysicalDevice candidate : physicals) {
        uint32_t families = 0;
        vkGetPhysicalDeviceQueueFamilyProperties(candidate, &families, nullptr);
        std::vector<VkQueueFamilyProperties> properties(families);
        vkGetPhysicalDeviceQueueFamilyProperties(candidate, &families, properties.data());
        for (uint32_t i = 0; i < families && family == UINT32_MAX; ++i) {
            VkBool32 supported = VK_FALSE;
            vkGetPhysicalDeviceSurfaceSupportKHR(candidate, i, surface, &supported);
            if ((properties[i].queueFlags & VK_QUEUE_GRAPHICS_BIT) && supported) {
                physical = candidate;
                family = i;
            }
        }
        if (family != UINT32_MAX) break;
    }
    if (family == UINT32_MAX) return 1;
    float priority = 1.0f;
    VkDeviceQueueCreateInfo queueInfo{ VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO };
    queueInfo.queueFamilyIndex = family;
    queueInfo.queueCount = 1;
    queueInfo.pQueuePriorities = &priority;
    const char* deviceExtensions[] = { VK_KHR_SWAPCHAIN_EXTENSION_NAME };
    VkDeviceCreateInfo deviceInfo{ VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO };
    deviceInfo.queueCreateInfoCount = 1;
    deviceInfo.pQueueCreateInfos = &queueInfo;
    deviceInfo.enabledExtensionCount = 1;
    deviceInfo.ppEnabledExtensionNames = deviceExtensions;
    VkDevice device = VK_NULL_HANDLE;
    if (vkCreateDevice(physical, &deviceInfo, nullptr, &device) != VK_SUCCESS) return 1;
#define VKD(name) auto name = reinterpret_cast<PFN_##name>(vkGetDeviceProcAddr(device, #name))
    VKD(vkGetDeviceQueue);
    VKD(vkCreateSwapchainKHR);
    VKD(vkGetSwapchainImagesKHR);
    VKD(vkAcquireNextImageKHR);
    VKD(vkQueuePresentKHR);
    VKD(vkCreateCommandPool);
    VKD(vkAllocateCommandBuffers);
    VKD(vkBeginCommandBuffer);
    VKD(vkEndCommandBuffer);
    VKD(vkResetCommandBuffer);
    VKD(vkCmdPipelineBarrier);
    VKD(vkCmdClearColorImage);
    VKD(vkQueueSubmit);
    VKD(vkCreateSemaphore);
    VKD(vkCreateFence);
    VKD(vkWaitForFences);
    VKD(vkResetFences);
    VKD(vkDeviceWaitIdle);
    VkQueue queue = VK_NULL_HANDLE;
    vkGetDeviceQueue(device, family, 0, &queue);
    VkSurfaceCapabilitiesKHR caps{};
    vkGetPhysicalDeviceSurfaceCapabilitiesKHR(physical, surface, &caps);
    uint32_t formatCount = 0;
    vkGetPhysicalDeviceSurfaceFormatsKHR(physical, surface, &formatCount, nullptr);
    std::vector<VkSurfaceFormatKHR> formats(formatCount);
    vkGetPhysicalDeviceSurfaceFormatsKHR(physical, surface, &formatCount, formats.data());
    VkSurfaceFormatKHR format = formats[0];
    for (VkSurfaceFormatKHR f : formats)
        if (f.format == VK_FORMAT_B8G8R8A8_UNORM) format = f;
    VkSwapchainCreateInfoKHR swapInfo{ VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR };
    swapInfo.surface = surface;
    swapInfo.minImageCount = caps.minImageCount + 1;
    swapInfo.imageFormat = format.format;
    swapInfo.imageColorSpace = format.colorSpace;
    swapInfo.imageExtent = caps.currentExtent;
    swapInfo.imageArrayLayers = 1;
    swapInfo.imageUsage = VK_IMAGE_USAGE_TRANSFER_DST_BIT;
    swapInfo.preTransform = caps.currentTransform;
    swapInfo.compositeAlpha = VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR;
    swapInfo.presentMode = VK_PRESENT_MODE_FIFO_KHR;
    swapInfo.clipped = VK_TRUE;
    VkSwapchainKHR swapchain = VK_NULL_HANDLE;
    if (vkCreateSwapchainKHR(device, &swapInfo, nullptr, &swapchain) != VK_SUCCESS) return 1;
    uint32_t imageCount = 0;
    vkGetSwapchainImagesKHR(device, swapchain, &imageCount, nullptr);
    std::vector<VkImage> images(imageCount);
    vkGetSwapchainImagesKHR(device, swapchain, &imageCount, images.data());
    VkCommandPoolCreateInfo poolInfo{ VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO };
    poolInfo.flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT;
    poolInfo.queueFamilyIndex = family;
    VkCommandPool pool = VK_NULL_HANDLE;
    vkCreateCommandPool(device, &poolInfo, nullptr, &pool);
    VkCommandBufferAllocateInfo allocate{ VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO };
    allocate.commandPool = pool;
    allocate.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
    allocate.commandBufferCount = 1;
    VkCommandBuffer command = VK_NULL_HANDLE;
    vkAllocateCommandBuffers(device, &allocate, &command);
    VkSemaphoreCreateInfo semaphoreInfo{ VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO };
    VkSemaphore acquired = VK_NULL_HANDLE, rendered = VK_NULL_HANDLE;
    vkCreateSemaphore(device, &semaphoreInfo, nullptr, &acquired);
    vkCreateSemaphore(device, &semaphoreInfo, nullptr, &rendered);
    VkFenceCreateInfo fenceInfo{ VK_STRUCTURE_TYPE_FENCE_CREATE_INFO, nullptr, VK_FENCE_CREATE_SIGNALED_BIT };
    VkFence fence = VK_NULL_HANDLE;
    vkCreateFence(device, &fenceInfo, nullptr, &fence);
    while (Pump()) {
        vkWaitForFences(device, 1, &fence, VK_TRUE, UINT64_MAX);
        vkResetFences(device, 1, &fence);
        uint32_t index = 0;
        if (vkAcquireNextImageKHR(device, swapchain, UINT64_MAX, acquired, VK_NULL_HANDLE, &index) != VK_SUCCESS) break;
        vkResetCommandBuffer(command, 0);
        VkCommandBufferBeginInfo begin{ VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO };
        vkBeginCommandBuffer(command, &begin);
        VkImageMemoryBarrier barrier{ VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER };
        barrier.oldLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        barrier.newLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
        barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.image = images[index];
        barrier.subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
        barrier.dstAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
        vkCmdPipelineBarrier(command, VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, nullptr, 0, nullptr, 1, &barrier);
        VkClearColorValue colour{ { 0.30f, 0.12f, Pulse() + 0.15f, 1.0f } };
        vkCmdClearColorImage(command, images[index], VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, &colour, 1, &barrier.subresourceRange);
        barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
        barrier.newLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;
        barrier.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
        barrier.dstAccessMask = 0;
        vkCmdPipelineBarrier(command, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT, 0, 0, nullptr, 0, nullptr, 1, &barrier);
        vkEndCommandBuffer(command);
        VkPipelineStageFlags stage = VK_PIPELINE_STAGE_TRANSFER_BIT;
        VkSubmitInfo submit{ VK_STRUCTURE_TYPE_SUBMIT_INFO };
        submit.waitSemaphoreCount = 1;
        submit.pWaitSemaphores = &acquired;
        submit.pWaitDstStageMask = &stage;
        submit.commandBufferCount = 1;
        submit.pCommandBuffers = &command;
        submit.signalSemaphoreCount = 1;
        submit.pSignalSemaphores = &rendered;
        vkQueueSubmit(queue, 1, &submit, fence);
        VkPresentInfoKHR present{ VK_STRUCTURE_TYPE_PRESENT_INFO_KHR };
        present.waitSemaphoreCount = 1;
        present.pWaitSemaphores = &rendered;
        present.swapchainCount = 1;
        present.pSwapchains = &swapchain;
        present.pImageIndices = &index;
        vkQueuePresentKHR(queue, &present);
        MaybeShoot();
    }
    vkDeviceWaitIdle(device);
    return 0;
}

}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int)
{
    const wchar_t* api = L"dx11";
    for (int i = 1; i < __argc; ++i) {
        if (wcscmp(__wargv[i], L"--seconds") == 0 && i + 1 < __argc) g_seconds = _wtoi(__wargv[++i]);
        else if (wcscmp(__wargv[i], L"--api") == 0 && i + 1 < __argc) api = __wargv[++i];
        else if (wcscmp(__wargv[i], L"--shot") == 0 && i + 2 < __argc) {
            g_shotAt = _wtoi(__wargv[++i]);
            g_shot = __wargv[++i];
        }
    }
    WNDCLASSEXW wc{ sizeof(wc) };
    wc.lpfnWndProc = Proc;
    wc.hInstance = instance;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.lpszClassName = L"ZerkOverlayHost";
    RegisterClassExW(&wc);
    RECT rect{ 0, 0, 1280, 720 };
    AdjustWindowRect(&rect, WS_OVERLAPPEDWINDOW, FALSE);
    wchar_t title[64];
    swprintf_s(title, L"Overlay test (%s)", api);
    g_window = CreateWindowExW(0, wc.lpszClassName, title, WS_OVERLAPPEDWINDOW | WS_VISIBLE, 80, 80, rect.right - rect.left, rect.bottom - rect.top,
                               nullptr, nullptr, instance, nullptr);
    g_start = GetTickCount64();
    if (wcscmp(api, L"dx12") == 0) return RunDx12();
    if (wcscmp(api, L"vulkan") == 0) return RunVulkan();
    return RunDx11();
}
