#include <windows.h>
#include <vulkan/vulkan.h>
#include <vulkan/vk_layer.h>

#include <cstring>
#include <memory>
#include <mutex>
#include <unordered_map>
#include <vector>

#include "backends/imgui_impl_vulkan.h"
#include "common.h"
#include "imgui.h"

#define ZERK_EXPORT extern "C" __declspec(dllexport)

namespace {

void* Key(const void* handle)
{
    return *reinterpret_cast<void* const*>(handle);
}

struct Instance {
    VkInstance handle = VK_NULL_HANDLE;
    PFN_vkGetInstanceProcAddr next = nullptr;
    PFN_vkDestroyInstance DestroyInstance = nullptr;
    PFN_vkGetPhysicalDeviceQueueFamilyProperties GetPhysicalDeviceQueueFamilyProperties = nullptr;
    PFN_vkGetPhysicalDeviceProperties GetPhysicalDeviceProperties = nullptr;
    uint32_t apiVersion = VK_API_VERSION_1_0;
};

struct Swapchain {
    VkSwapchainKHR handle = VK_NULL_HANDLE;
    VkFormat format = VK_FORMAT_UNDEFINED;
    VkExtent2D extent{};
    std::vector<VkImage> images;
    std::vector<VkImageView> views;
    std::vector<VkFramebuffer> framebuffers;
    std::vector<VkCommandBuffer> commands;
    std::vector<VkFence> fences;
    std::vector<VkSemaphore> semaphores;
    bool built = false;
};

struct Device {
    VkDevice handle = VK_NULL_HANDLE;
    VkPhysicalDevice physical = VK_NULL_HANDLE;
    Instance* instance = nullptr;
    PFN_vkGetDeviceProcAddr next = nullptr;
    PFN_vkSetDeviceLoaderData setLoaderData = nullptr;
    std::unordered_map<VkQueue, uint32_t> queueFamilies;
    std::vector<VkQueueFamilyProperties> families;

    PFN_vkDestroyDevice DestroyDevice = nullptr;
    PFN_vkGetDeviceQueue GetDeviceQueue = nullptr;
    PFN_vkGetDeviceQueue2 GetDeviceQueue2 = nullptr;
    PFN_vkCreateSwapchainKHR CreateSwapchainKHR = nullptr;
    PFN_vkDestroySwapchainKHR DestroySwapchainKHR = nullptr;
    PFN_vkGetSwapchainImagesKHR GetSwapchainImagesKHR = nullptr;
    PFN_vkQueuePresentKHR QueuePresentKHR = nullptr;
    PFN_vkAllocateCommandBuffers AllocateCommandBuffers = nullptr;
    PFN_vkFreeCommandBuffers FreeCommandBuffers = nullptr;
    PFN_vkCreateCommandPool CreateCommandPool = nullptr;
    PFN_vkDestroyCommandPool DestroyCommandPool = nullptr;
    PFN_vkCreateRenderPass CreateRenderPass = nullptr;
    PFN_vkDestroyRenderPass DestroyRenderPass = nullptr;
    PFN_vkCreateImageView CreateImageView = nullptr;
    PFN_vkDestroyImageView DestroyImageView = nullptr;
    PFN_vkCreateFramebuffer CreateFramebuffer = nullptr;
    PFN_vkDestroyFramebuffer DestroyFramebuffer = nullptr;
    PFN_vkCreateFence CreateFence = nullptr;
    PFN_vkDestroyFence DestroyFence = nullptr;
    PFN_vkWaitForFences WaitForFences = nullptr;
    PFN_vkResetFences ResetFences = nullptr;
    PFN_vkCreateSemaphore CreateSemaphore = nullptr;
    PFN_vkDestroySemaphore DestroySemaphore = nullptr;
    PFN_vkResetCommandBuffer ResetCommandBuffer = nullptr;
    PFN_vkBeginCommandBuffer BeginCommandBuffer = nullptr;
    PFN_vkEndCommandBuffer EndCommandBuffer = nullptr;
    PFN_vkCmdBeginRenderPass CmdBeginRenderPass = nullptr;
    PFN_vkCmdEndRenderPass CmdEndRenderPass = nullptr;
    PFN_vkQueueSubmit QueueSubmit = nullptr;
    PFN_vkDeviceWaitIdle DeviceWaitIdle = nullptr;

    Swapchain swapchain;
    VkCommandPool pool = VK_NULL_HANDLE;
    uint32_t poolFamily = UINT32_MAX;
    VkRenderPass renderPass = VK_NULL_HANDLE;
    VkFormat renderPassFormat = VK_FORMAT_UNDEFINED;
    bool imguiReady = false;
};

std::mutex g_lock;
std::unordered_map<void*, std::unique_ptr<Instance>> g_instances;
std::unordered_map<void*, std::unique_ptr<Device>> g_devices;
Device* g_imguiDevice = nullptr;
bool g_sharedOpen = false;

template <typename T>
void Load(Device& d, T& target, const char* name)
{
    target = reinterpret_cast<T>(d.next(d.handle, name));
}

Instance* InstanceFor(const void* handle)
{
    auto it = g_instances.find(Key(handle));
    return it == g_instances.end() ? nullptr : it->second.get();
}

Device* DeviceFor(const void* handle)
{
    auto it = g_devices.find(Key(handle));
    return it == g_devices.end() ? nullptr : it->second.get();
}

VKAPI_ATTR VkResult VKAPI_CALL AllocateCommandBuffersWrapped(VkDevice device, const VkCommandBufferAllocateInfo* info, VkCommandBuffer* buffers)
{
    Device* d = DeviceFor(device);
    if (!d) return VK_ERROR_INITIALIZATION_FAILED;
    VkResult result = d->AllocateCommandBuffers(device, info, buffers);
    if (result == VK_SUCCESS && d->setLoaderData)
        for (uint32_t i = 0; i < info->commandBufferCount; ++i) d->setLoaderData(device, buffers[i]);
    return result;
}

PFN_vkVoidFunction ImGuiLoader(const char* name, void* user)
{
    auto* d = static_cast<Device*>(user);
    if (std::strcmp(name, "vkAllocateCommandBuffers") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&AllocateCommandBuffersWrapped);
    if (PFN_vkVoidFunction f = d->next(d->handle, name)) return f;
    return d->instance->next(d->instance->handle, name);
}

void DestroySwapchainResources(Device& d)
{
    Swapchain& s = d.swapchain;
    if (!s.built) return;
    d.DeviceWaitIdle(d.handle);
    for (VkFramebuffer f : s.framebuffers) d.DestroyFramebuffer(d.handle, f, nullptr);
    for (VkImageView v : s.views) d.DestroyImageView(d.handle, v, nullptr);
    for (VkFence f : s.fences) d.DestroyFence(d.handle, f, nullptr);
    for (VkSemaphore sem : s.semaphores) d.DestroySemaphore(d.handle, sem, nullptr);
    if (!s.commands.empty()) d.FreeCommandBuffers(d.handle, d.pool, static_cast<uint32_t>(s.commands.size()), s.commands.data());
    s.framebuffers.clear();
    s.views.clear();
    s.fences.clear();
    s.semaphores.clear();
    s.commands.clear();
    s.built = false;
}

bool EnsureRenderPass(Device& d, VkFormat format)
{
    if (d.renderPass && d.renderPassFormat == format) return true;
    if (d.renderPass) {
        d.DeviceWaitIdle(d.handle);
        d.DestroyRenderPass(d.handle, d.renderPass, nullptr);
        d.renderPass = VK_NULL_HANDLE;
    }
    VkAttachmentDescription attachment{};
    attachment.format = format;
    attachment.samples = VK_SAMPLE_COUNT_1_BIT;
    attachment.loadOp = VK_ATTACHMENT_LOAD_OP_LOAD;
    attachment.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
    attachment.stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
    attachment.stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
    attachment.initialLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;
    attachment.finalLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;
    VkAttachmentReference colour{ 0, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL };
    VkSubpassDescription subpass{};
    subpass.pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS;
    subpass.colorAttachmentCount = 1;
    subpass.pColorAttachments = &colour;
    VkSubpassDependency dependency{};
    dependency.srcSubpass = VK_SUBPASS_EXTERNAL;
    dependency.dstSubpass = 0;
    dependency.srcStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    dependency.dstStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    dependency.dstAccessMask = VK_ACCESS_COLOR_ATTACHMENT_READ_BIT | VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
    VkRenderPassCreateInfo info{ VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO };
    info.attachmentCount = 1;
    info.pAttachments = &attachment;
    info.subpassCount = 1;
    info.pSubpasses = &subpass;
    info.dependencyCount = 1;
    info.pDependencies = &dependency;
    if (d.CreateRenderPass(d.handle, &info, nullptr, &d.renderPass) != VK_SUCCESS) return false;
    d.renderPassFormat = format;
    if (d.imguiReady) {
        ImGui_ImplVulkan_PipelineInfo pipeline{};
        pipeline.RenderPass = d.renderPass;
        ImGui_ImplVulkan_CreateMainPipeline(&pipeline);
    }
    return true;
}

bool BuildSwapchain(Device& d)
{
    Swapchain& s = d.swapchain;
    if (s.built) return true;
    if (!EnsureRenderPass(d, s.format)) return false;
    uint32_t count = 0;
    if (d.GetSwapchainImagesKHR(d.handle, s.handle, &count, nullptr) != VK_SUCCESS || count == 0) return false;
    s.images.resize(count);
    d.GetSwapchainImagesKHR(d.handle, s.handle, &count, s.images.data());
    s.views.assign(count, VK_NULL_HANDLE);
    s.framebuffers.assign(count, VK_NULL_HANDLE);
    s.fences.assign(count, VK_NULL_HANDLE);
    s.semaphores.assign(count, VK_NULL_HANDLE);
    s.commands.assign(count, VK_NULL_HANDLE);
    VkCommandBufferAllocateInfo allocate{ VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO };
    allocate.commandPool = d.pool;
    allocate.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
    allocate.commandBufferCount = count;
    s.built = true;
    if (AllocateCommandBuffersWrapped(d.handle, &allocate, s.commands.data()) != VK_SUCCESS) {
        s.commands.clear();
        DestroySwapchainResources(d);
        return false;
    }
    for (uint32_t i = 0; i < count; ++i) {
        VkImageViewCreateInfo view{ VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO };
        view.image = s.images[i];
        view.viewType = VK_IMAGE_VIEW_TYPE_2D;
        view.format = s.format;
        view.subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
        VkFramebufferCreateInfo framebuffer{ VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO };
        framebuffer.renderPass = d.renderPass;
        framebuffer.attachmentCount = 1;
        framebuffer.width = s.extent.width;
        framebuffer.height = s.extent.height;
        framebuffer.layers = 1;
        VkFenceCreateInfo fence{ VK_STRUCTURE_TYPE_FENCE_CREATE_INFO, nullptr, VK_FENCE_CREATE_SIGNALED_BIT };
        VkSemaphoreCreateInfo semaphore{ VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO };
        if (d.CreateImageView(d.handle, &view, nullptr, &s.views[i]) != VK_SUCCESS) break;
        framebuffer.pAttachments = &s.views[i];
        if (d.CreateFramebuffer(d.handle, &framebuffer, nullptr, &s.framebuffers[i]) != VK_SUCCESS ||
            d.CreateFence(d.handle, &fence, nullptr, &s.fences[i]) != VK_SUCCESS ||
            d.CreateSemaphore(d.handle, &semaphore, nullptr, &s.semaphores[i]) != VK_SUCCESS)
            break;
        if (i + 1 == count) return true;
    }
    DestroySwapchainResources(d);
    return false;
}

bool InitImGuiVulkan(Device& d, VkQueue queue, uint32_t family)
{
    if (g_imguiDevice && g_imguiDevice != &d) return false;
    VkCommandPoolCreateInfo pool{ VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO };
    pool.flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT;
    pool.queueFamilyIndex = family;
    if (d.CreateCommandPool(d.handle, &pool, nullptr, &d.pool) != VK_SUCCESS) return false;
    d.poolFamily = family;
    if (!EnsureRenderPass(d, d.swapchain.format)) return false;

    VkPhysicalDeviceProperties properties{};
    d.instance->GetPhysicalDeviceProperties(d.physical, &properties);
    uint32_t api = d.instance->apiVersion < properties.apiVersion ? d.instance->apiVersion : properties.apiVersion;
    if (!ImGui_ImplVulkan_LoadFunctions(api, ImGuiLoader, &d)) return false;
    zerk::InitImGui();
    ImGui_ImplVulkan_InitInfo info{};
    info.ApiVersion = api;
    info.Instance = d.instance->handle;
    info.PhysicalDevice = d.physical;
    info.Device = d.handle;
    info.QueueFamily = family;
    info.Queue = queue;
    info.DescriptorPoolSize = 16;
    info.MinImageCount = 2;
    info.ImageCount = static_cast<uint32_t>(d.swapchain.images.size() < 2 ? 2 : d.swapchain.images.size());
    info.PipelineInfoMain.RenderPass = d.renderPass;
    if (!ImGui_ImplVulkan_Init(&info)) {
        ImGui::DestroyContext();
        return false;
    }
    d.imguiReady = true;
    g_imguiDevice = &d;
    zerk::SetApi(zerk::DrawApi::Vulkan);
    zerk::SetState(zerk::DllState::Drawing);
    return true;
}

void ShutdownImGui(Device& d)
{
    if (!d.imguiReady) return;
    ImGui_ImplVulkan_Shutdown();
    ImGui::DestroyContext();
    d.imguiReady = false;
    g_imguiDevice = nullptr;
}

bool Draw(Device& d, VkQueue queue, const VkPresentInfoKHR* present, VkSemaphore& signal)
{
    if (zerk::Failed() || !d.swapchain.handle || !zerk::ShouldDraw()) return false;
    uint32_t imageIndex = UINT32_MAX;
    for (uint32_t i = 0; i < present->swapchainCount; ++i)
        if (present->pSwapchains[i] == d.swapchain.handle) imageIndex = present->pImageIndices[i];
    if (imageIndex == UINT32_MAX) return false;
    auto family = d.queueFamilies.find(queue);
    if (family == d.queueFamilies.end() || family->second >= d.families.size() || !(d.families[family->second].queueFlags & VK_QUEUE_GRAPHICS_BIT)) return false;
    if (!d.imguiReady) {
        if (d.swapchain.images.empty()) {
            uint32_t count = 0;
            d.GetSwapchainImagesKHR(d.handle, d.swapchain.handle, &count, nullptr);
            d.swapchain.images.resize(count);
        }
        if (!InitImGuiVulkan(d, queue, family->second)) {
            zerk::Fail(zerk::DllState::Failed);
            return false;
        }
    }
    if (family->second != d.poolFamily || !BuildSwapchain(d)) return false;
    Swapchain& s = d.swapchain;
    if (imageIndex >= s.images.size()) return false;

    d.WaitForFences(d.handle, 1, &s.fences[imageIndex], VK_TRUE, 1000000000ull);
    d.ResetFences(d.handle, 1, &s.fences[imageIndex]);
    VkCommandBuffer command = s.commands[imageIndex];
    d.ResetCommandBuffer(command, 0);
    VkCommandBufferBeginInfo begin{ VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO };
    begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
    d.BeginCommandBuffer(command, &begin);

    float width = static_cast<float>(s.extent.width), height = static_cast<float>(s.extent.height);
    zerk::BeginFrame(width, height);
    ImGui_ImplVulkan_NewFrame();
    ImGui::NewFrame();
    zerk::BuildFrame(width, height);
    ImGui::Render();

    VkRenderPassBeginInfo pass{ VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO };
    pass.renderPass = d.renderPass;
    pass.framebuffer = s.framebuffers[imageIndex];
    pass.renderArea.extent = s.extent;
    d.CmdBeginRenderPass(command, &pass, VK_SUBPASS_CONTENTS_INLINE);
    ImGui_ImplVulkan_RenderDrawData(ImGui::GetDrawData(), command);
    d.CmdEndRenderPass(command);
    d.EndCommandBuffer(command);

    std::vector<VkPipelineStageFlags> stages(present->waitSemaphoreCount, VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT);
    VkSubmitInfo submit{ VK_STRUCTURE_TYPE_SUBMIT_INFO };
    submit.waitSemaphoreCount = present->waitSemaphoreCount;
    submit.pWaitSemaphores = present->pWaitSemaphores;
    submit.pWaitDstStageMask = stages.data();
    submit.commandBufferCount = 1;
    submit.pCommandBuffers = &command;
    submit.signalSemaphoreCount = 1;
    submit.pSignalSemaphores = &s.semaphores[imageIndex];
    if (d.QueueSubmit(queue, 1, &submit, s.fences[imageIndex]) != VK_SUCCESS) return false;
    signal = s.semaphores[imageIndex];
    zerk::CountFrame();
    return true;
}

bool SafeDraw(Device& d, VkQueue queue, const VkPresentInfoKHR* present, VkSemaphore& signal)
{
    __try {
        return Draw(d, queue, present, signal);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        zerk::Fail(zerk::DllState::Failed);
        return false;
    }
}

VKAPI_ATTR VkResult VKAPI_CALL QueuePresentKHR(VkQueue queue, const VkPresentInfoKHR* present)
{
    std::lock_guard guard(g_lock);
    Device* d = DeviceFor(queue);
    if (!d) return VK_ERROR_DEVICE_LOST;
    VkSemaphore signal = VK_NULL_HANDLE;
    if (!SafeDraw(*d, queue, present, signal)) return d->QueuePresentKHR(queue, present);
    VkPresentInfoKHR copy = *present;
    copy.waitSemaphoreCount = 1;
    copy.pWaitSemaphores = &signal;
    return d->QueuePresentKHR(queue, &copy);
}

VKAPI_ATTR VkResult VKAPI_CALL CreateSwapchainKHR(VkDevice device, const VkSwapchainCreateInfoKHR* info, const VkAllocationCallbacks* allocator, VkSwapchainKHR* swapchain)
{
    std::lock_guard guard(g_lock);
    Device* d = DeviceFor(device);
    if (!d) return VK_ERROR_INITIALIZATION_FAILED;
    VkSwapchainCreateInfoKHR copy = *info;
    copy.imageUsage |= VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
    VkResult result = d->CreateSwapchainKHR(device, &copy, allocator, swapchain);
    if (result != VK_SUCCESS) result = d->CreateSwapchainKHR(device, info, allocator, swapchain);
    if (result != VK_SUCCESS) return result;
    bool usable = (copy.imageUsage & VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT) && info->imageExtent.width >= 640 && info->imageExtent.height >= 360;
    if (usable && (!d->swapchain.handle || info->oldSwapchain == d->swapchain.handle)) {
        DestroySwapchainResources(*d);
        d->swapchain = Swapchain{};
        d->swapchain.handle = *swapchain;
        d->swapchain.format = info->imageFormat;
        d->swapchain.extent = info->imageExtent;
    }
    return result;
}

VKAPI_ATTR void VKAPI_CALL DestroySwapchainKHR(VkDevice device, VkSwapchainKHR swapchain, const VkAllocationCallbacks* allocator)
{
    std::lock_guard guard(g_lock);
    Device* d = DeviceFor(device);
    if (!d) return;
    if (swapchain != VK_NULL_HANDLE && swapchain == d->swapchain.handle) {
        DestroySwapchainResources(*d);
        d->swapchain = Swapchain{};
    }
    d->DestroySwapchainKHR(device, swapchain, allocator);
}

VKAPI_ATTR void VKAPI_CALL GetDeviceQueue(VkDevice device, uint32_t family, uint32_t index, VkQueue* queue)
{
    std::lock_guard guard(g_lock);
    Device* d = DeviceFor(device);
    if (!d) return;
    d->GetDeviceQueue(device, family, index, queue);
    if (*queue) d->queueFamilies[*queue] = family;
}

VKAPI_ATTR void VKAPI_CALL GetDeviceQueue2(VkDevice device, const VkDeviceQueueInfo2* info, VkQueue* queue)
{
    std::lock_guard guard(g_lock);
    Device* d = DeviceFor(device);
    if (!d || !d->GetDeviceQueue2) return;
    d->GetDeviceQueue2(device, info, queue);
    if (*queue) d->queueFamilies[*queue] = info->queueFamilyIndex;
}

VKAPI_ATTR void VKAPI_CALL DestroyDevice(VkDevice device, const VkAllocationCallbacks* allocator)
{
    std::unique_ptr<Device> owned;
    {
        std::lock_guard guard(g_lock);
        auto it = g_devices.find(Key(device));
        if (it == g_devices.end()) return;
        owned = std::move(it->second);
        g_devices.erase(it);
        Device& d = *owned;
        DestroySwapchainResources(d);
        if (d.imguiReady) {
            d.DeviceWaitIdle(d.handle);
            ShutdownImGui(d);
        }
        if (d.renderPass) d.DestroyRenderPass(d.handle, d.renderPass, nullptr);
        if (d.pool) d.DestroyCommandPool(d.handle, d.pool, nullptr);
    }
    owned->DestroyDevice(device, allocator);
}

VKAPI_ATTR VkResult VKAPI_CALL CreateDevice(VkPhysicalDevice physical, const VkDeviceCreateInfo* info, const VkAllocationCallbacks* allocator, VkDevice* device)
{
    auto* link = static_cast<VkLayerDeviceCreateInfo*>(const_cast<void*>(info->pNext));
    while (link && !(link->sType == VK_STRUCTURE_TYPE_LOADER_DEVICE_CREATE_INFO && link->function == VK_LAYER_LINK_INFO))
        link = static_cast<VkLayerDeviceCreateInfo*>(const_cast<void*>(link->pNext));
    auto* callback = static_cast<VkLayerDeviceCreateInfo*>(const_cast<void*>(info->pNext));
    while (callback && !(callback->sType == VK_STRUCTURE_TYPE_LOADER_DEVICE_CREATE_INFO && callback->function == VK_LOADER_DATA_CALLBACK))
        callback = static_cast<VkLayerDeviceCreateInfo*>(const_cast<void*>(callback->pNext));
    if (!link) return VK_ERROR_INITIALIZATION_FAILED;
    PFN_vkGetInstanceProcAddr nextInstance = link->u.pLayerInfo->pfnNextGetInstanceProcAddr;
    PFN_vkGetDeviceProcAddr nextDevice = link->u.pLayerInfo->pfnNextGetDeviceProcAddr;
    link->u.pLayerInfo = link->u.pLayerInfo->pNext;

    Instance* instance;
    {
        std::lock_guard guard(g_lock);
        instance = InstanceFor(physical);
    }
    auto create = reinterpret_cast<PFN_vkCreateDevice>(nextInstance(instance ? instance->handle : VK_NULL_HANDLE, "vkCreateDevice"));
    if (!create) return VK_ERROR_INITIALIZATION_FAILED;
    VkResult result = create(physical, info, allocator, device);
    if (result != VK_SUCCESS || !instance) return result;

    auto d = std::make_unique<Device>();
    d->handle = *device;
    d->physical = physical;
    d->instance = instance;
    d->next = nextDevice;
    d->setLoaderData = callback ? callback->u.pfnSetDeviceLoaderData : nullptr;
    uint32_t familyCount = 0;
    instance->GetPhysicalDeviceQueueFamilyProperties(physical, &familyCount, nullptr);
    d->families.resize(familyCount);
    instance->GetPhysicalDeviceQueueFamilyProperties(physical, &familyCount, d->families.data());
    Load(*d, d->DestroyDevice, "vkDestroyDevice");
    Load(*d, d->GetDeviceQueue, "vkGetDeviceQueue");
    Load(*d, d->GetDeviceQueue2, "vkGetDeviceQueue2");
    Load(*d, d->CreateSwapchainKHR, "vkCreateSwapchainKHR");
    Load(*d, d->DestroySwapchainKHR, "vkDestroySwapchainKHR");
    Load(*d, d->GetSwapchainImagesKHR, "vkGetSwapchainImagesKHR");
    Load(*d, d->QueuePresentKHR, "vkQueuePresentKHR");
    Load(*d, d->AllocateCommandBuffers, "vkAllocateCommandBuffers");
    Load(*d, d->FreeCommandBuffers, "vkFreeCommandBuffers");
    Load(*d, d->CreateCommandPool, "vkCreateCommandPool");
    Load(*d, d->DestroyCommandPool, "vkDestroyCommandPool");
    Load(*d, d->CreateRenderPass, "vkCreateRenderPass");
    Load(*d, d->DestroyRenderPass, "vkDestroyRenderPass");
    Load(*d, d->CreateImageView, "vkCreateImageView");
    Load(*d, d->DestroyImageView, "vkDestroyImageView");
    Load(*d, d->CreateFramebuffer, "vkCreateFramebuffer");
    Load(*d, d->DestroyFramebuffer, "vkDestroyFramebuffer");
    Load(*d, d->CreateFence, "vkCreateFence");
    Load(*d, d->DestroyFence, "vkDestroyFence");
    Load(*d, d->WaitForFences, "vkWaitForFences");
    Load(*d, d->ResetFences, "vkResetFences");
    Load(*d, d->CreateSemaphore, "vkCreateSemaphore");
    Load(*d, d->DestroySemaphore, "vkDestroySemaphore");
    Load(*d, d->ResetCommandBuffer, "vkResetCommandBuffer");
    Load(*d, d->BeginCommandBuffer, "vkBeginCommandBuffer");
    Load(*d, d->EndCommandBuffer, "vkEndCommandBuffer");
    Load(*d, d->CmdBeginRenderPass, "vkCmdBeginRenderPass");
    Load(*d, d->CmdEndRenderPass, "vkCmdEndRenderPass");
    Load(*d, d->QueueSubmit, "vkQueueSubmit");
    Load(*d, d->DeviceWaitIdle, "vkDeviceWaitIdle");
    std::lock_guard guard(g_lock);
    g_devices[Key(*device)] = std::move(d);
    return result;
}

VKAPI_ATTR void VKAPI_CALL DestroyInstance(VkInstance instance, const VkAllocationCallbacks* allocator)
{
    PFN_vkDestroyInstance destroy = nullptr;
    {
        std::lock_guard guard(g_lock);
        auto it = g_instances.find(Key(instance));
        if (it == g_instances.end()) return;
        destroy = it->second->DestroyInstance;
        g_instances.erase(it);
    }
    destroy(instance, allocator);
}

VKAPI_ATTR VkResult VKAPI_CALL CreateInstance(const VkInstanceCreateInfo* info, const VkAllocationCallbacks* allocator, VkInstance* instance)
{
    auto* link = static_cast<VkLayerInstanceCreateInfo*>(const_cast<void*>(info->pNext));
    while (link && !(link->sType == VK_STRUCTURE_TYPE_LOADER_INSTANCE_CREATE_INFO && link->function == VK_LAYER_LINK_INFO))
        link = static_cast<VkLayerInstanceCreateInfo*>(const_cast<void*>(link->pNext));
    if (!link) return VK_ERROR_INITIALIZATION_FAILED;
    PFN_vkGetInstanceProcAddr next = link->u.pLayerInfo->pfnNextGetInstanceProcAddr;
    link->u.pLayerInfo = link->u.pLayerInfo->pNext;
    auto create = reinterpret_cast<PFN_vkCreateInstance>(next(VK_NULL_HANDLE, "vkCreateInstance"));
    if (!create) return VK_ERROR_INITIALIZATION_FAILED;
    VkResult result = create(info, allocator, instance);
    if (result != VK_SUCCESS) return result;

    auto data = std::make_unique<Instance>();
    data->handle = *instance;
    data->next = next;
    data->apiVersion = info->pApplicationInfo && info->pApplicationInfo->apiVersion ? info->pApplicationInfo->apiVersion : VK_API_VERSION_1_0;
    data->DestroyInstance = reinterpret_cast<PFN_vkDestroyInstance>(next(*instance, "vkDestroyInstance"));
    data->GetPhysicalDeviceQueueFamilyProperties = reinterpret_cast<PFN_vkGetPhysicalDeviceQueueFamilyProperties>(next(*instance, "vkGetPhysicalDeviceQueueFamilyProperties"));
    data->GetPhysicalDeviceProperties = reinterpret_cast<PFN_vkGetPhysicalDeviceProperties>(next(*instance, "vkGetPhysicalDeviceProperties"));
    std::lock_guard guard(g_lock);
    if (!g_sharedOpen) {
        g_sharedOpen = zerk::OpenShared();
        zerk::SetState(zerk::DllState::Hooked);
    }
    g_instances[Key(*instance)] = std::move(data);
    return result;
}

PFN_vkVoidFunction DeviceFunction(const char* name)
{
    if (std::strcmp(name, "vkDestroyDevice") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&DestroyDevice);
    if (std::strcmp(name, "vkGetDeviceQueue") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&GetDeviceQueue);
    if (std::strcmp(name, "vkGetDeviceQueue2") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&GetDeviceQueue2);
    if (std::strcmp(name, "vkCreateSwapchainKHR") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&CreateSwapchainKHR);
    if (std::strcmp(name, "vkDestroySwapchainKHR") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&DestroySwapchainKHR);
    if (std::strcmp(name, "vkQueuePresentKHR") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&QueuePresentKHR);
    return nullptr;
}

VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL GetDeviceProcAddr(VkDevice device, const char* name);

VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL GetInstanceProcAddr(VkInstance instance, const char* name)
{
    if (std::strcmp(name, "vkGetInstanceProcAddr") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&GetInstanceProcAddr);
    if (std::strcmp(name, "vkGetDeviceProcAddr") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&GetDeviceProcAddr);
    if (std::strcmp(name, "vkCreateInstance") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&CreateInstance);
    if (std::strcmp(name, "vkDestroyInstance") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&DestroyInstance);
    if (std::strcmp(name, "vkCreateDevice") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&CreateDevice);
    if (PFN_vkVoidFunction f = DeviceFunction(name)) return f;
    if (!instance) return nullptr;
    std::lock_guard guard(g_lock);
    Instance* data = InstanceFor(instance);
    return data ? data->next(instance, name) : nullptr;
}

VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL GetDeviceProcAddr(VkDevice device, const char* name)
{
    if (std::strcmp(name, "vkGetDeviceProcAddr") == 0) return reinterpret_cast<PFN_vkVoidFunction>(&GetDeviceProcAddr);
    if (PFN_vkVoidFunction f = DeviceFunction(name)) return f;
    std::lock_guard guard(g_lock);
    Device* d = DeviceFor(device);
    return d ? d->next(device, name) : nullptr;
}

}

ZERK_EXPORT VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL vkGetInstanceProcAddr(VkInstance instance, const char* name)
{
    return GetInstanceProcAddr(instance, name);
}

ZERK_EXPORT VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL vkGetDeviceProcAddr(VkDevice device, const char* name)
{
    return GetDeviceProcAddr(device, name);
}

#pragma comment(linker, "/EXPORT:vkNegotiateLoaderLayerInterfaceVersion")

extern "C" VKAPI_ATTR VkResult VKAPI_CALL vkNegotiateLoaderLayerInterfaceVersion(VkNegotiateLayerInterface* negotiate)
{
    if (!negotiate || negotiate->sType != LAYER_NEGOTIATE_INTERFACE_STRUCT) return VK_ERROR_INITIALIZATION_FAILED;
    if (negotiate->loaderLayerInterfaceVersion >= 2) {
        negotiate->pfnGetInstanceProcAddr = &GetInstanceProcAddr;
        negotiate->pfnGetDeviceProcAddr = &GetDeviceProcAddr;
        negotiate->pfnGetPhysicalDeviceProcAddr = nullptr;
        negotiate->loaderLayerInterfaceVersion = 2;
    }
    return VK_SUCCESS;
}
