#include <windows.h>
#include <d3d11_1.h>
#include <wrl/client.h>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <memory>
#include <mutex>
#include <share.h>
#include <string>
#include <thread>
#include "Upscaler.h"

// Shared core of both native DLLs. The upscaler backend (NVIDIA NGX SDK or the OptiScaler bridge)
// is chosen at link time; this file contains no vendor SDK code.
using Microsoft::WRL::ComPtr;
namespace backend = bw::backend;

struct Frame {
    int abi, cameraId, frameIndex, mode;
    ID3D11Resource *color, *depth, *motion, *output;
    int renderWidth, renderHeight, outputWidth, outputHeight;
    float jitterX, jitterY, motionScaleX, motionScaleY;
    int historyEpoch, verify, reversedDepth;
    float cameraNear, cameraFar, cameraFov, deltaMilliseconds;
    int quality, preset;
};
static_assert(sizeof(Frame) == 120, "Frame ABI must match managed Pack=8");

namespace {
std::atomic<int> status{0};
std::atomic<bool> retryRequested{false};
// Render thread only. Set while the colour texture's device is removed; cleared once a live
// device is bound. Losses are counted so that an upscaler that itself hangs the GPU is latched
// off instead of being rebound after every device reset.
std::atomic<bool> waitingForDevice{false};
int deviceLosses = 0;
constexpr int MaxDeviceRecoveries = 3;
std::mutex logMutex;
FILE* logFile = nullptr; // Guarded by logMutex; open from BW_Initialize for the process lifetime.
std::wstring dataDirectory, runtimeDirectory;

// Starts this process's log session: the previous native.log becomes native.log.old and a new
// native.log begins with a header. Later calls keep the open session.
void OpenLog() {
    std::lock_guard<std::mutex> guard(logMutex);
    if (logFile) return;
    const std::wstring path = dataDirectory + L"\\native.log";
    const BOOL rotated = MoveFileExW(path.c_str(), (path + L".old").c_str(), MOVEFILE_REPLACE_EXISTING);
    const DWORD rotateError = rotated ? ERROR_SUCCESS : GetLastError();
    // If rotation failed for a reason other than a missing file, append rather than discard the old log.
    // Shared for writing so that a second process (a lingering or parallel game instance) still logs.
    logFile = _wfsopen(path.c_str(), L"ab", _SH_DENYNO);
    if (!logFile) return;
    SYSTEMTIME local{}, utc{};
    GetLocalTime(&local);
    GetSystemTime(&utc);
    fprintf(logFile, "==== Big Beautiful Walk native log session: %04u-%02u-%02u %02u:%02u:%02u local "
        "(%04u-%02u-%02u %02u:%02u:%02u UTC), process %lu ====\n",
        local.wYear, local.wMonth, local.wDay, local.wHour, local.wMinute, local.wSecond,
        utc.wYear, utc.wMonth, utc.wDay, utc.wHour, utc.wMinute, utc.wSecond, GetCurrentProcessId());
    if (rotateError != ERROR_SUCCESS && rotateError != ERROR_FILE_NOT_FOUND)
        fprintf(logFile, "Previous native.log could not be rotated (error %lu); appending to it.\n", rotateError);
    fflush(logFile);
}
}

void bw::Log(const char* format, ...) {
    std::lock_guard<std::mutex> guard(logMutex);
    if (!logFile) return;
    SYSTEMTIME time{};
    GetLocalTime(&time);
    fprintf(logFile, "%04u-%02u-%02u %02u:%02u:%02u.%03u [%lu] ", time.wYear, time.wMonth, time.wDay,
        time.wHour, time.wMinute, time.wSecond, time.wMilliseconds, GetCurrentThreadId());
    va_list args;
    va_start(args, format);
    vfprintf(logFile, format, args);
    va_end(args);
    fputc('\n', logFile);
    // Flushed per line: this log is read after crashes and device loss.
    fflush(logFile);
}

namespace {
using bw::Log;

bool Describe(ID3D11Resource* resource, D3D11_TEXTURE2D_DESC& desc) {
    if (!resource) return false;
    ComPtr<ID3D11Texture2D> texture;
    if (FAILED(resource->QueryInterface(IID_PPV_ARGS(&texture)))) return false;
    texture->GetDesc(&desc);
    return desc.ArraySize == 1 && desc.SampleDesc.Count == 1;
}

struct State {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11DeviceContext1> context1;
    ComPtr<ID3DDeviceContextState> pluginState;
    int width = 0, height = 0, outWidth = 0, outHeight = 0, cameraId = 0, epoch = -1, lastFrame = -1;
    unsigned flags = 0;
    int quality = -1, preset = -1;
    // Mode of the last logged texture-contract line; -1 logs the next frame (set on bind and retry).
    int contractMode = -1;
    unsigned long long evaluations = 0;
    bool initialized = false, verified = false;
};

// The engine owns the process lifetime. Explicit GPU-idle teardown is used for feature recreation.
// Avoid calling graphics/NGX APIs from a DLL destructor after Unity has destroyed its device.
State& Engine() { static State* state = new State(); return *state; }

const char* RemovedReasonName(HRESULT reason) {
    switch (reason) {
    case S_OK: return "device not removed";
    case DXGI_ERROR_DEVICE_HUNG: return "DXGI_ERROR_DEVICE_HUNG";
    case DXGI_ERROR_DEVICE_REMOVED: return "DXGI_ERROR_DEVICE_REMOVED";
    case DXGI_ERROR_DEVICE_RESET: return "DXGI_ERROR_DEVICE_RESET";
    case DXGI_ERROR_DRIVER_INTERNAL_ERROR: return "DXGI_ERROR_DRIVER_INTERNAL_ERROR";
    case DXGI_ERROR_INVALID_CALL: return "DXGI_ERROR_INVALID_CALL";
    default: return "unrecognised reason";
    }
}

// Records the device's removal state after a failed D3D11 or NGX call.
void LogRemovedReason(ID3D11Device* device, const char* failed) {
    if (!device) return;
    const HRESULT reason = device->GetDeviceRemovedReason();
    Log("%s failed; GetDeviceRemovedReason=0x%08x (%s)", failed, unsigned(reason), RemovedReasonName(reason));
}

void LogAdapter(ID3D11Device* device) {
    ComPtr<IDXGIDevice> dxgiDevice;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    if (FAILED(device->QueryInterface(IID_PPV_ARGS(&dxgiDevice))) || FAILED(dxgiDevice->GetAdapter(&adapter)) ||
        FAILED(adapter->GetDesc(&desc))) {
        Log("D3D11 device bound; adapter description unavailable.");
        return;
    }
    Log("D3D11 device bound: adapter=\"%ls\" vendor=0x%04x device=0x%04x subsystem=0x%08x revision=0x%02x "
        "dedicatedVideoMemoryMB=%llu featureLevel=0x%x", desc.Description, desc.VendorId, desc.DeviceId, desc.SubSysId,
        desc.Revision, static_cast<unsigned long long>(desc.DedicatedVideoMemory >> 20), unsigned(device->GetFeatureLevel()));
}

bool WaitGpu(State& state) {
    D3D11_QUERY_DESC desc{D3D11_QUERY_EVENT, 0};
    ComPtr<ID3D11Query> query;
    if (FAILED(state.device->CreateQuery(&desc, &query))) { LogRemovedReason(state.device.Get(), "GPU-completion query creation"); return false; }
    state.context->End(query.Get());
    state.context->Flush();
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(3);
    for (;;) {
        BOOL complete = FALSE;
        const HRESULT result = state.context->GetData(query.Get(), &complete, sizeof(complete), 0);
        if (FAILED(result)) { LogRemovedReason(state.device.Get(), "GPU-completion query"); return false; }
        if (result == S_OK && complete) return true;
        if (std::chrono::steady_clock::now() >= deadline) { LogRemovedReason(state.device.Get(), "GPU-completion wait (3 s timeout)"); return false; }
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
}

struct RestoreContext {
    State& state;
    ComPtr<ID3DDeviceContextState> previous;
    explicit RestoreContext(State& value) : state(value) {
        state.context1->SwapDeviceContextState(state.pluginState.Get(), &previous);
    }
    ~RestoreContext() { state.context1->SwapDeviceContextState(previous.Get(), nullptr); }
};

// Releases the backend and every reference to the bound device, returning State to its unbound
// defaults so that the next evaluation binds afresh. Must not run inside a RestoreContext scope.
void Unbind(State& state) {
    if (!state.device) return;
    const ComPtr<ID3D11Device> device = state.device;
    if (SUCCEEDED(device->GetDeviceRemovedReason()) && backend::HasFeature() && !WaitGpu(state))
        Log("GPU completion not confirmed before device teardown; releasing %s state regardless.", backend::Name());
    {
        RestoreContext restore(state);
        backend::Shutdown(device.Get());
    }
    state = State{};
    Log("Released %s and D3D11 state for the previous device.", backend::Name());
}

// Binds State to the device that owns `color`. A different device, or removal of the bound one,
// tears down the previous binding first; a removed device is never bound.
bool BindDevice(State& state, ID3D11Resource* color) {
    ComPtr<ID3D11Device> device;
    color->GetDevice(&device);
    if (!device) { Log("D3D11 device binding failed: the colour texture has no device."); return false; }
    if (state.device) {
        const HRESULT reason = state.device->GetDeviceRemovedReason();
        if (device.Get() == state.device.Get() && SUCCEEDED(reason)) return true;
        if (device.Get() != state.device.Get())
            Log("D3D11 device changed; previous device GetDeviceRemovedReason=0x%08x (%s).", unsigned(reason), RemovedReasonName(reason));
        else
            Log("D3D11 device removed: GetDeviceRemovedReason=0x%08x (%s).", unsigned(reason), RemovedReasonName(reason));
        Unbind(state);
    }
    const HRESULT reason = device->GetDeviceRemovedReason();
    if (FAILED(reason)) {
        if (!waitingForDevice)
            Log("D3D11 device binding refused: GetDeviceRemovedReason=0x%08x (%s).", unsigned(reason), RemovedReasonName(reason));
        return false;
    }
    // Commit nothing until every interface and the saved context state exist, so a retry
    // after a partial failure rebinds instead of evaluating without context restoration.
    ComPtr<ID3D11DeviceContext> context;
    device->GetImmediateContext(&context);
    ComPtr<ID3D11Device1> device1;
    ComPtr<ID3D11DeviceContext1> context1;
    if (!context || FAILED(device.As(&device1)) || FAILED(context.As(&context1))) {
        LogRemovedReason(device.Get(), "D3D11.1 device/context interface query");
        return false;
    }
    D3D_FEATURE_LEVEL level = device->GetFeatureLevel(), selected{};
    ComPtr<ID3DDeviceContextState> pluginState;
    HRESULT result = device1->CreateDeviceContextState(0, &level, 1, D3D11_SDK_VERSION,
        __uuidof(ID3D11Device), &selected, &pluginState);
    if (FAILED(result) || !pluginState) {
        Log("Context-state creation failed: 0x%08x", unsigned(result));
        LogRemovedReason(device.Get(), "Context-state creation");
        return false;
    }
    state.device = device;
    state.context = context;
    state.context1 = context1;
    state.pluginState = pluginState;
    LogAdapter(device.Get());
    return true;
}

bool InitializeBackend(State& state) {
    if (state.initialized) return true;
    // The backend initializes once per bound device; a retry only repeats the steps that failed before.
    state.initialized = backend::Initialize(state.device.Get(), dataDirectory, runtimeDirectory);
    if (!state.initialized) LogRemovedReason(state.device.Get(), "Backend initialization");
    return state.initialized;
}

bool EnsureFeature(State& state, const Frame& frame, const D3D11_TEXTURE2D_DESC& color,
                   const D3D11_TEXTURE2D_DESC& motion) {
    unsigned flags = bw::FlagAutoExposure;
    if (frame.reversedDepth) flags |= bw::FlagDepthInverted;
    if (motion.Width <= unsigned(frame.renderWidth) && motion.Height <= unsigned(frame.renderHeight))
        flags |= bw::FlagMVLowRes;
    if (color.Format == DXGI_FORMAT_R16G16B16A16_FLOAT || color.Format == DXGI_FORMAT_R11G11B10_FLOAT ||
        color.Format == DXGI_FORMAT_R32G32B32A32_FLOAT) flags |= bw::FlagIsHDR;
    if (backend::HasFeature() && state.width == frame.renderWidth && state.height == frame.renderHeight &&
        state.outWidth == frame.outputWidth && state.outHeight == frame.outputHeight && state.flags == flags &&
        state.quality == frame.quality && state.preset == frame.preset) return true;
    if (backend::HasFeature()) {
        if (!WaitGpu(state)) { Log("Feature resize abandoned: GPU completion not confirmed."); return false; }
        backend::Release();
    }
    const bw::CreateInputs create{unsigned(frame.renderWidth), unsigned(frame.renderHeight),
        unsigned(frame.outputWidth), unsigned(frame.outputHeight), frame.quality, frame.preset, flags};
    if (!backend::Create(state.context.Get(), create)) { LogRemovedReason(state.device.Get(), "Feature creation"); return false; }
    state.width = frame.renderWidth; state.height = frame.renderHeight;
    state.outWidth = frame.outputWidth; state.outHeight = frame.outputHeight; state.flags = flags;
    state.quality = frame.quality; state.preset = frame.preset;
    state.lastFrame = -1; state.verified = false;
    return true;
}

ComPtr<ID3D11Texture2D> Capture(State& state, ID3D11Resource* resource) {
    D3D11_TEXTURE2D_DESC desc{};
    if (!Describe(resource, desc)) return {};
    desc.BindFlags = 0; desc.MiscFlags = 0; desc.Usage = D3D11_USAGE_STAGING; desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> texture;
    if (SUCCEEDED(state.device->CreateTexture2D(&desc, nullptr, &texture)))
        state.context->CopyResource(texture.Get(), resource);
    return texture;
}

float HalfFloat(unsigned short bits) {
    const unsigned sign = unsigned(bits & 0x8000) << 16;
    unsigned exponent = (bits >> 10) & 31, mantissa = bits & 1023, value;
    if (!exponent) {
        if (!mantissa) value = sign;
        else {
            int shift = 0;
            while (!(mantissa & 1024)) { mantissa <<= 1; ++shift; }
            value = sign | (unsigned(113 - shift) << 23) | ((mantissa & 1023) << 13);
        }
    } else if (exponent == 31) value = sign | 0x7f800000 | (mantissa << 13);
    else value = sign | ((exponent + 112) << 23) | (mantissa << 13);
    float output;
    memcpy(&output, &value, sizeof(output));
    return output;
}

void Verify(State& state, ID3D11Texture2D* before, ID3D11Texture2D* after) {
    D3D11_MAPPED_SUBRESOURCE a{}, b{};
    if (FAILED(state.context->Map(before, 0, D3D11_MAP_READ, 0, &a))) return;
    if (FAILED(state.context->Map(after, 0, D3D11_MAP_READ, 0, &b))) { state.context->Unmap(before, 0); return; }
    double absolute = 0; size_t count = 0, changed = 0;
    for (int y = 0; y < state.outHeight; y += 8) {
        const auto* rowA = reinterpret_cast<const unsigned short*>(static_cast<const char*>(a.pData) + size_t(y) * a.RowPitch);
        const auto* rowB = reinterpret_cast<const unsigned short*>(static_cast<const char*>(b.pData) + size_t(y) * b.RowPitch);
        for (int x = 0; x < state.outWidth; x += 8) for (int channel = 0; channel < 3; ++channel) {
            const float delta = std::abs(HalfFloat(rowA[x * 4 + channel]) - HalfFloat(rowB[x * 4 + channel]));
            if (!std::isfinite(delta)) continue;
            absolute += delta; ++count; if (delta > 0.0001f) ++changed;
        }
    }
    state.context->Unmap(before, 0); state.context->Unmap(after, 0);
    Log("A/B pixel evidence: %s versus bilinear, samples=%zu changed=%zu mean_absolute_linear_RGB_difference=%.8f",
        backend::Name(), count, changed, count ? absolute / double(count) : 0);
    state.verified = true;
}

// A failure caused by a removed device is not latched: status returns to 0 (bilinear fallback,
// "waiting") and later frames rebind as soon as Unity supplies a live device. Any other failure
// latches status -1 until the player retries.
void Fail(ID3D11Resource* color, const char* message) {
    ComPtr<ID3D11Device> device;
    color->GetDevice(&device);
    if (device && FAILED(device->GetDeviceRemovedReason())) {
        if (waitingForDevice) { status = 0; return; }
        if (++deviceLosses <= MaxDeviceRecoveries) {
            waitingForDevice = true;
            Log("D3D11 device lost (%d of %d recoveries this session); upscaling resumes when Unity supplies a live device.",
                deviceLosses, MaxDeviceRecoveries);
            status = 0;
            return;
        }
        Log("D3D11 device lost again after %d recoveries this session; upscaling stays stopped until Retry.", MaxDeviceRecoveries);
        status = -1;
        return;
    }
    if (message) Log("%s", message);
    status = -1;
}

void Evaluate(Frame& frame) {
    auto& state = Engine();
    D3D11_TEXTURE2D_DESC color{}, depth{}, motion{}, output{};
    if (!Describe(frame.color, color) || !Describe(frame.depth, depth) || !Describe(frame.motion, motion)) {
        // Probe mode keeps queueing after a failure, so only the transition into failure is logged.
        if (status.exchange(-1) >= 0) Log("Rejected missing or unsupported texture contract.");
        return;
    }
    // Logged on the first frame after a bind or retry, on every mode change and every 300 frames.
    // Bypass mode never sets a status, so the status cannot be used to detect the first frame.
    if (frame.frameIndex % 300 == 0 || frame.mode != state.contractMode) {
        state.contractMode = frame.mode;
        Log("URP texture contract frame=%d mode=%d color=%ux%u fmt=%u depth=%ux%u fmt=%u motion=%ux%u fmt=%u jitter=(%.5f,%.5f) MVscale=(%.1f,%.1f)",
            frame.frameIndex, frame.mode, color.Width, color.Height, unsigned(color.Format), depth.Width, depth.Height,
            unsigned(depth.Format), motion.Width, motion.Height, unsigned(motion.Format), frame.jitterX, frame.jitterY,
            frame.motionScaleX, frame.motionScaleY);
    }
    if (frame.mode == 0) { status = 1; return; }
    if (status < 0) return;
    if (!Describe(frame.output, output) || color.Width != unsigned(frame.renderWidth) || color.Height != unsigned(frame.renderHeight) ||
        output.Width != unsigned(frame.outputWidth) || output.Height != unsigned(frame.outputHeight) ||
        (output.Format != DXGI_FORMAT_R16G16B16A16_FLOAT && output.Format != DXGI_FORMAT_R16G16B16A16_TYPELESS)) {
        Log("Rejected colour/output contract: colour=%ux%u expected=%dx%d output=%ux%u fmt=%u array=%u samples=%u expected=%dx%d.",
            color.Width, color.Height, frame.renderWidth, frame.renderHeight, output.Width, output.Height,
            unsigned(output.Format), output.ArraySize, output.SampleDesc.Count, frame.outputWidth, frame.outputHeight);
        status = -1; return;
    }
    if (!BindDevice(state, frame.color)) { Fail(frame.color, "D3D11 device/context binding failed."); return; }
    if (waitingForDevice.exchange(false)) Log("Live D3D11 device bound; upscaling resumes.");
    RestoreContext restore(state);
    if (!InitializeBackend(state) || !EnsureFeature(state, frame, color, motion)) { Fail(frame.color, nullptr); return; }
    if (frame.mode == 2) { state.lastFrame = -1; return; }
    const bool verify = frame.verify && !state.verified && state.evaluations >= 30;
    auto before = verify ? Capture(state, frame.output) : ComPtr<ID3D11Texture2D>{};
    bw::EvaluateInputs evaluate{};
    evaluate.color = frame.color; evaluate.output = frame.output;
    evaluate.depth = frame.depth; evaluate.motion = frame.motion;
    evaluate.jitterX = frame.jitterX; evaluate.jitterY = frame.jitterY;
    evaluate.motionScaleX = frame.motionScaleX; evaluate.motionScaleY = frame.motionScaleY;
    evaluate.renderWidth = unsigned(frame.renderWidth); evaluate.renderHeight = unsigned(frame.renderHeight);
    evaluate.reset = state.lastFrame < 0 || state.cameraId != frame.cameraId || state.epoch != frame.historyEpoch || frame.frameIndex > state.lastFrame + 1;
    evaluate.cameraNear = frame.reversedDepth ? frame.cameraFar : frame.cameraNear;
    evaluate.cameraFar = frame.reversedDepth ? frame.cameraNear : frame.cameraFar;
    evaluate.cameraFov = frame.cameraFov;
    evaluate.deltaMilliseconds = frame.deltaMilliseconds;
    unsigned result = 0;
    if (!backend::Evaluate(state.context.Get(), evaluate, result)) {
        Log("%s EvaluateFeature failed result=0x%08x", backend::Name(), result);
        LogRemovedReason(state.device.Get(), "Feature evaluation");
        Fail(frame.color, nullptr); return;
    }
    ++state.evaluations;
    state.lastFrame = frame.frameIndex; state.cameraId = frame.cameraId; state.epoch = frame.historyEpoch;
    if (state.evaluations == 1 || state.evaluations % 300 == 0) {
        Log("%s EvaluateFeature succeeded result=0x%08x evaluations=%llu reset=%d", backend::Name(), result,
            state.evaluations, evaluate.reset);
        Log("Camera inputs near=%.4f far=%.1f verticalFovRadians=%.5f", frame.cameraNear, frame.cameraFar, frame.cameraFov);
        backend::ReportFrameGeneration(state.evaluations);
    }
    if (before) { auto after = Capture(state, frame.output); if (after) Verify(state, before.Get(), after.Get()); }
    status = 2;
}

void __stdcall RenderEvent(int eventId, void* pointer) {
    if (eventId != 1 || !pointer) return;
    std::unique_ptr<Frame> frame(static_cast<Frame*>(pointer));
    if (retryRequested.exchange(false)) { status = 0; Engine().contractMode = -1; }
    try { Evaluate(*frame); }
    catch (...) { Log("Unhandled native %s exception; integration disabled.", backend::Name()); status = -1; }
    for (auto* resource : {frame->color, frame->depth, frame->motion, frame->output}) if (resource) resource->Release();
}
}

extern "C" __declspec(dllexport) void BW_Initialize(const wchar_t* data, const wchar_t* runtime) {
    dataDirectory = data; runtimeDirectory = runtime;
    OpenLog();
    Log("Big Beautiful Walk native 0.8.8 loaded; backend=%s; frame ABI=%zu", backend::Name(), sizeof(Frame));
    if (!backend::Attach(runtimeDirectory)) status = -1;
}
extern "C" __declspec(dllexport) int BW_FrameSize() { return sizeof(Frame); }
extern "C" __declspec(dllexport) int BW_Status() { return retryRequested.load() ? 0 : status.load(); }
// Re-entry happens on the render thread; callers never mutate backend/device state.
extern "C" __declspec(dllexport) void BW_RequestRetry() { retryRequested = true; }
extern "C" __declspec(dllexport) void* BW_GetRenderEvent() { return reinterpret_cast<void*>(&RenderEvent); }
extern "C" __declspec(dllexport) Frame* BW_Queue(const Frame* input) {
    if (!input || input->abi != 3 || input->quality < 0 || input->quality > 5 || input->preset < 0 || input->preset > 13 ||
        !input->color || !input->depth || !input->motion || !input->output) return nullptr;
    auto frame = std::make_unique<Frame>(*input);
    for (auto* resource : {frame->color, frame->depth, frame->motion, frame->output}) if (resource) resource->AddRef();
    return frame.release();
}
