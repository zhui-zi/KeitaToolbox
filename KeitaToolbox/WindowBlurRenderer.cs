using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using KernelDevice = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device;

namespace KeitaToolbox;

internal readonly record struct WindowBlurGpuParams(
    int Iterations,
    float Radius,
    bool HalfResolution,
    float Desaturation,
    float Brightness);

internal sealed unsafe class WindowBlurRenderer : IDisposable
{
    private const uint ThreadGroupSize = 8;

    private const string HlslSource = """
        Texture2D<float4> InputTex : register(t0);
        RWTexture2D<float4> OutputTex : register(u0);
        SamplerState LinearClamp : register(s0);

        cbuffer BlurParams : register(b0)
        {
            uint2 DstSize;
            float2 InvDstSize;
            float2 Direction;
            float Desaturation;
            float Brightness;
            float ApplyFinish;
            float UseTentDownsample;
            float2 Padding;
        };

        [numthreads(8, 8, 1)]
        void CSDownsample(uint3 tid : SV_DispatchThreadID)
        {
            if (tid.x >= DstSize.x || tid.y >= DstSize.y)
                return;

            float2 uv = (float2(tid.xy) + 0.5) * InvDstSize;
            float3 rgb;
            if (UseTentDownsample > 0.5)
            {
                float2 d = InvDstSize * 0.25;
                rgb  = InputTex.SampleLevel(LinearClamp, uv + float2(-d.x, -d.y), 0).rgb;
                rgb += InputTex.SampleLevel(LinearClamp, uv + float2( d.x, -d.y), 0).rgb;
                rgb += InputTex.SampleLevel(LinearClamp, uv + float2(-d.x,  d.y), 0).rgb;
                rgb += InputTex.SampleLevel(LinearClamp, uv + float2( d.x,  d.y), 0).rgb;
                rgb *= 0.25;
            }
            else
            {
                rgb = InputTex.SampleLevel(LinearClamp, uv, 0).rgb;
            }

            OutputTex[tid.xy] = float4(rgb, 1.0);
        }

        [numthreads(8, 8, 1)]
        void CSBlur(uint3 tid : SV_DispatchThreadID)
        {
            if (tid.x >= DstSize.x || tid.y >= DstSize.y)
                return;

            float2 uv = (float2(tid.xy) + 0.5) * InvDstSize;

            // Bilinear-optimized 13-tap Gaussian kernel (sigma = 2.5, 7 hardware taps).
            float3 sum = InputTex.SampleLevel(LinearClamp, uv, 0).rgb * 0.1610034;

            float2 off1 = Direction * 1.440286;
            sum += InputTex.SampleLevel(LinearClamp, uv + off1, 0).rgb * 0.2655373;
            sum += InputTex.SampleLevel(LinearClamp, uv - off1, 0).rgb * 0.2655373;

            float2 off2 = Direction * 3.363547;
            sum += InputTex.SampleLevel(LinearClamp, uv + off2, 0).rgb * 0.1231336;
            sum += InputTex.SampleLevel(LinearClamp, uv - off2, 0).rgb * 0.1231336;

            float2 off3 = Direction * 5.293180;
            sum += InputTex.SampleLevel(LinearClamp, uv + off3, 0).rgb * 0.0308273;
            sum += InputTex.SampleLevel(LinearClamp, uv - off3, 0).rgb * 0.0308273;

            if (ApplyFinish > 0.5)
            {
                float luma = dot(sum, float3(0.2126, 0.7152, 0.0722));
                sum = lerp(sum, float3(luma, luma, luma), Desaturation);
                sum = saturate(sum * Brightness);
            }

            OutputTex[tid.xy] = float4(sum, 1.0);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurConstants
    {
        public uint DstWidth;
        public uint DstHeight;
        public float InvDstWidth;
        public float InvDstHeight;
        public float DirX;
        public float DirY;
        public float Desaturation;
        public float Brightness;
        public float ApplyFinish;
        public float UseTentDownsample;
        public float Padding0;
        public float Padding1;
    }

    private readonly List<nint> retiredComObjects = [];

    private ID3D11Device* device;
    private ID3D11ComputeShader* downsampleShader;
    private ID3D11ComputeShader* blurShader;
    private ID3D11SamplerState* linearClampSampler;
    private ID3D11Buffer* constantBuffer;

    private ID3D11Texture2D* captureTex;
    private ID3D11ShaderResourceView* captureSrv;

    private ID3D11Texture2D* pingTex;
    private ID3D11ShaderResourceView* pingSrv;
    private ID3D11UnorderedAccessView* pingUav;

    private ID3D11Texture2D* pongTex;
    private ID3D11ShaderResourceView* pongSrv;
    private ID3D11UnorderedAccessView* pongUav;

    private uint captureWidth;
    private uint captureHeight;
    private DXGI_FORMAT captureFormat;
    private uint blurWidth;
    private uint blurHeight;
    private bool currentHalfRes;
    private bool hasValidBlurredFrame;
    private bool permanentlyFaulted;
    private bool disposed;

    public nint BlurredSrvHandle =>
        !disposed && !permanentlyFaulted && hasValidBlurredFrame && pingSrv != null
            ? (nint)pingSrv
            : nint.Zero;

    public bool IsFaulted => permanentlyFaulted;
    public string LastError { get; private set; } = string.Empty;
    public uint BlurTextureWidth => blurWidth;
    public uint BlurTextureHeight => blurHeight;
    public uint CaptureTextureWidth => captureWidth;
    public uint CaptureTextureHeight => captureHeight;

    public void ResetFault()
    {
        permanentlyFaulted = false;
        LastError = string.Empty;
    }

    public void ReleaseRetiredResources()
    {
        if (retiredComObjects.Count == 0)
            return;

        for (var i = 0; i < retiredComObjects.Count; i++)
        {
            var ptr = (IUnknown*)retiredComObjects[i];
            if (ptr != null)
                ptr->Release();
        }

        retiredComObjects.Clear();
    }

    // Frees all GPU capture/ping/pong textures immediately when called between frames on the render thread.
    public void ReleaseAllTexturesNow()
    {
        RetireTextures();
        ReleaseRetiredResources();
    }

    public void CaptureAndBlurFromActiveContext(in WindowBlurGpuParams gpuParams)
    {
        if (disposed || permanentlyFaulted)
            return;

        ID3D11DeviceContext* context = null;
        ID3D11RenderTargetView* savedRtv = null;
        ID3D11DepthStencilView* savedDsv = null;
        ID3D11Resource* backbufferResource = null;
        ID3D11Texture2D* backbufferTex = null;
        ID3D11Device* activeDevice = null;
        var unboundRenderTargets = false;

        try
        {
            var kernelDevice = KernelDevice.Instance();
            if (kernelDevice == null)
                return;

            context = (ID3D11DeviceContext*)kernelDevice->D3D11DeviceContext;
            if (context == null)
                return;

            context->OMGetRenderTargets(1, &savedRtv, &savedDsv);
            if (savedRtv == null)
                return;

            savedRtv->GetResource(&backbufferResource);
            if (backbufferResource == null)
                return;

            var tex2dGuid = typeof(ID3D11Texture2D).GUID;
            if (backbufferResource->QueryInterface(&tex2dGuid, (void**)&backbufferTex).FAILED ||
                backbufferTex == null)
            {
                return;
            }

            D3D11_TEXTURE2D_DESC rtDesc = default;
            backbufferTex->GetDesc(&rtDesc);
            if (rtDesc.Width < 4 || rtDesc.Height < 4 || rtDesc.SampleDesc.Count > 1)
                return;

            savedRtv->GetDevice(&activeDevice);
            if (activeDevice == null)
                return;

            if (!EnsureDeviceResources(activeDevice))
                return;

            if (!EnsureTextures(activeDevice, rtDesc.Width, rtDesc.Height, rtDesc.Format, gpuParams.HalfResolution))
                return;

            // Unbind RTV and PS slot 0 before copying and dispatching compute shaders to prevent D3D11 hazards.
            ID3D11ShaderResourceView* nullSrv = null;
            ID3D11UnorderedAccessView* nullUav = null;
            context->PSSetShaderResources(0, 1, &nullSrv);
            context->OMSetRenderTargets(0, null, null);
            unboundRenderTargets = true;

            context->CopyResource((ID3D11Resource*)captureTex, (ID3D11Resource*)backbufferTex);

            var groupsX = (blurWidth + ThreadGroupSize - 1) / ThreadGroupSize;
            var groupsY = (blurHeight + ThreadGroupSize - 1) / ThreadGroupSize;
            var invW = 1f / blurWidth;
            var invH = 1f / blurHeight;

            var samplerPtr = linearClampSampler;
            var cbPtr = constantBuffer;
            context->CSSetSamplers(0, 1, &samplerPtr);
            context->CSSetConstantBuffers(0, 1, &cbPtr);

            // Pass 0: copy / half-res tent downsample into pingTex.
            var constants = new BlurConstants
            {
                DstWidth = blurWidth,
                DstHeight = blurHeight,
                InvDstWidth = invW,
                InvDstHeight = invH,
                UseTentDownsample = gpuParams.HalfResolution ? 1f : 0f,
            };
            UpdateConstantBuffer(context, in constants);

            var srcSrv = captureSrv;
            var dstUav = pingUav;
            context->CSSetShader(downsampleShader, null, 0);
            context->CSSetShaderResources(0, 1, &srcSrv);
            context->CSSetUnorderedAccessViews(0, 1, &dstUav, null);
            context->Dispatch(groupsX, groupsY, 1);
            context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
            context->CSSetShaderResources(0, 1, &nullSrv);

            // Passes 1..N: separable horizontal and vertical Gaussian passes (ping <-> pong).
            context->CSSetShader(blurShader, null, 0);
            var iterations = Math.Clamp(gpuParams.Iterations, WindowBlurPolicy.MinIterations, WindowBlurPolicy.MaxIterations);
            var stepScale = Math.Clamp(gpuParams.Radius, WindowBlurPolicy.MinBlurRadius, WindowBlurPolicy.MaxBlurRadius);

            for (var i = 0; i < iterations; i++)
            {
                // Horizontal pass: ping -> pong.
                constants = new BlurConstants
                {
                    DstWidth = blurWidth,
                    DstHeight = blurHeight,
                    InvDstWidth = invW,
                    InvDstHeight = invH,
                    DirX = invW * stepScale,
                    DirY = 0f,
                    Desaturation = gpuParams.Desaturation,
                    Brightness = gpuParams.Brightness,
                    ApplyFinish = 0f,
                };
                UpdateConstantBuffer(context, in constants);

                srcSrv = pingSrv;
                dstUav = pongUav;
                context->CSSetShaderResources(0, 1, &srcSrv);
                context->CSSetUnorderedAccessViews(0, 1, &dstUav, null);
                context->Dispatch(groupsX, groupsY, 1);
                context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                context->CSSetShaderResources(0, 1, &nullSrv);

                // Vertical pass: pong -> ping (final pass also applies frosted desaturation and brightness).
                var isFinalPass = i == iterations - 1;
                constants = new BlurConstants
                {
                    DstWidth = blurWidth,
                    DstHeight = blurHeight,
                    InvDstWidth = invW,
                    InvDstHeight = invH,
                    DirX = 0f,
                    DirY = invH * stepScale,
                    Desaturation = gpuParams.Desaturation,
                    Brightness = gpuParams.Brightness,
                    ApplyFinish = isFinalPass ? 1f : 0f,
                };
                UpdateConstantBuffer(context, in constants);

                srcSrv = pongSrv;
                dstUav = pingUav;
                context->CSSetShaderResources(0, 1, &srcSrv);
                context->CSSetUnorderedAccessViews(0, 1, &dstUav, null);
                context->Dispatch(groupsX, groupsY, 1);
                context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                context->CSSetShaderResources(0, 1, &nullSrv);
            }

            // Unbind compute stage cleanly.
            ID3D11Buffer* nullCb = null;
            ID3D11SamplerState* nullSampler = null;
            context->CSSetShader(null, null, 0);
            context->CSSetConstantBuffers(0, 1, &nullCb);
            context->CSSetSamplers(0, 1, &nullSampler);

            hasValidBlurredFrame = true;
        }
        catch (Exception ex)
        {
            Fault("ComputeShader 模糊渲染失败", ex);
        }
        finally
        {
            if (unboundRenderTargets && context != null)
                context->OMSetRenderTargets(1, &savedRtv, savedDsv);

            if (activeDevice != null)
                activeDevice->Release();
            if (backbufferTex != null)
                backbufferTex->Release();
            if (backbufferResource != null)
                backbufferResource->Release();
            if (savedDsv != null)
                savedDsv->Release();
            if (savedRtv != null)
                savedRtv->Release();
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        hasValidBlurredFrame = false;

        RetireTextures();
        ReleaseRetiredResources();
        ReleaseDeviceResources();
    }

    private bool EnsureDeviceResources(ID3D11Device* activeDevice)
    {
        if (device == activeDevice &&
            downsampleShader != null &&
            blurShader != null &&
            linearClampSampler != null &&
            constantBuffer != null)
        {
            return true;
        }

        if (device != null && device != activeDevice)
        {
            RetireTextures();
            ReleaseDeviceResources();
        }

        try
        {
            device = activeDevice;
            device->AddRef();

            downsampleShader = CreateComputeShader(device, "CSDownsample"u8);
            blurShader = CreateComputeShader(device, "CSBlur"u8);

            var samplerDesc = new D3D11_SAMPLER_DESC
            {
                Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
                AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,
                MinLOD = 0f,
                MaxLOD = float.MaxValue,
            };
            ID3D11SamplerState* createdSampler = null;
            ThrowIfFailed(device->CreateSamplerState(&samplerDesc, &createdSampler), "CreateSamplerState");
            linearClampSampler = createdSampler;

            var cbDesc = new D3D11_BUFFER_DESC
            {
                ByteWidth = (uint)Marshal.SizeOf<BlurConstants>(),
                Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
                CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
            };
            ID3D11Buffer* createdCb = null;
            ThrowIfFailed(device->CreateBuffer(&cbDesc, null, &createdCb), "CreateBuffer(BlurConstants)");
            constantBuffer = createdCb;

            return true;
        }
        catch (Exception ex)
        {
            ReleaseDeviceResources();
            Fault("初始化 D3D11 ComputeShader 资源失败", ex);
            return false;
        }
    }

    private bool EnsureTextures(
        ID3D11Device* activeDevice,
        uint rtWidth,
        uint rtHeight,
        DXGI_FORMAT rtFormat,
        bool halfRes)
    {
        if (captureTex != null &&
            pingTex != null &&
            pongTex != null &&
            captureWidth == rtWidth &&
            captureHeight == rtHeight &&
            captureFormat == rtFormat &&
            currentHalfRes == halfRes)
        {
            return true;
        }

        // Retire previously allocated resources so any ImDrawCmd still referencing the old SRV this frame stays valid.
        RetireTextures();

        ID3D11Texture2D* newCaptureTex = null;
        ID3D11ShaderResourceView* newCaptureSrv = null;
        ID3D11Texture2D* newPingTex = null;
        ID3D11ShaderResourceView* newPingSrv = null;
        ID3D11UnorderedAccessView* newPingUav = null;
        ID3D11Texture2D* newPongTex = null;
        ID3D11ShaderResourceView* newPongSrv = null;
        ID3D11UnorderedAccessView* newPongUav = null;

        try
        {
            var captureTexFormat = ToCaptureTextureFormat(rtFormat);
            var captureSrvFormat = ToCaptureSrvFormat(rtFormat);

            var captureDesc = new D3D11_TEXTURE2D_DESC
            {
                Width = rtWidth,
                Height = rtHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = captureTexFormat,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
            };
            ThrowIfFailed(activeDevice->CreateTexture2D(&captureDesc, null, &newCaptureTex), "CreateTexture2D(Capture)");

            var captureSrvDesc = new D3D11_SHADER_RESOURCE_VIEW_DESC
            {
                Format = captureSrvFormat,
                ViewDimension = D3D_SRV_DIMENSION.D3D11_SRV_DIMENSION_TEXTURE2D,
            };
            captureSrvDesc.Anonymous.Texture2D.MipLevels = 1;
            captureSrvDesc.Anonymous.Texture2D.MostDetailedMip = 0;
            ThrowIfFailed(
                activeDevice->CreateShaderResourceView((ID3D11Resource*)newCaptureTex, &captureSrvDesc, &newCaptureSrv),
                "CreateSRV(Capture)");

            var (targetW, targetH, _) = WindowBlurPolicy.ComputeBlurTargetSize(rtWidth, rtHeight, halfRes);

            var blurTexDesc = new D3D11_TEXTURE2D_DESC
            {
                Width = targetW,
                Height = targetH,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS),
            };
            ThrowIfFailed(activeDevice->CreateTexture2D(&blurTexDesc, null, &newPingTex), "CreateTexture2D(Ping)");
            ThrowIfFailed(
                activeDevice->CreateShaderResourceView((ID3D11Resource*)newPingTex, null, &newPingSrv),
                "CreateSRV(Ping)");
            ThrowIfFailed(
                activeDevice->CreateUnorderedAccessView((ID3D11Resource*)newPingTex, null, &newPingUav),
                "CreateUAV(Ping)");

            ThrowIfFailed(activeDevice->CreateTexture2D(&blurTexDesc, null, &newPongTex), "CreateTexture2D(Pong)");
            ThrowIfFailed(
                activeDevice->CreateShaderResourceView((ID3D11Resource*)newPongTex, null, &newPongSrv),
                "CreateSRV(Pong)");
            ThrowIfFailed(
                activeDevice->CreateUnorderedAccessView((ID3D11Resource*)newPongTex, null, &newPongUav),
                "CreateUAV(Pong)");

            captureTex = newCaptureTex;
            captureSrv = newCaptureSrv;
            pingTex = newPingTex;
            pingSrv = newPingSrv;
            pingUav = newPingUav;
            pongTex = newPongTex;
            pongSrv = newPongSrv;
            pongUav = newPongUav;

            captureWidth = rtWidth;
            captureHeight = rtHeight;
            captureFormat = rtFormat;
            blurWidth = targetW;
            blurHeight = targetH;
            currentHalfRes = halfRes;
            return true;
        }
        catch (Exception ex)
        {
            SafeRelease(ref newPongUav);
            SafeRelease(ref newPongSrv);
            SafeRelease(ref newPongTex);
            SafeRelease(ref newPingUav);
            SafeRelease(ref newPingSrv);
            SafeRelease(ref newPingTex);
            SafeRelease(ref newCaptureSrv);
            SafeRelease(ref newCaptureTex);
            Fault("创建模糊渲染纹理失败", ex);
            return false;
        }
    }

    private void RetireTextures()
    {
        hasValidBlurredFrame = false;
        Retire(ref captureSrv);
        Retire(ref captureTex);
        Retire(ref pingUav);
        Retire(ref pingSrv);
        Retire(ref pingTex);
        Retire(ref pongUav);
        Retire(ref pongSrv);
        Retire(ref pongTex);
        captureWidth = 0;
        captureHeight = 0;
        blurWidth = 0;
        blurHeight = 0;
    }

    private void Retire<T>(ref T* ptr)
        where T : unmanaged
    {
        if (ptr == null)
            return;

        retiredComObjects.Add((nint)ptr);
        ptr = null;
    }

    private void ReleaseDeviceResources()
    {
        SafeRelease(ref constantBuffer);
        SafeRelease(ref linearClampSampler);
        SafeRelease(ref blurShader);
        SafeRelease(ref downsampleShader);
        SafeRelease(ref device);
    }

    private static void SafeRelease<T>(ref T* ptr)
        where T : unmanaged
    {
        if (ptr == null)
            return;

        ((IUnknown*)ptr)->Release();
        ptr = null;
    }

    private void UpdateConstantBuffer(ID3D11DeviceContext* context, in BlurConstants constants)
    {
        D3D11_MAPPED_SUBRESOURCE mapped = default;
        ThrowIfFailed(
            context->Map((ID3D11Resource*)constantBuffer, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped),
            "Map(BlurConstants)");
        try
        {
            *(BlurConstants*)mapped.pData = constants;
        }
        finally
        {
            context->Unmap((ID3D11Resource*)constantBuffer, 0);
        }
    }

    private static ID3D11ComputeShader* CreateComputeShader(ID3D11Device* activeDevice, ReadOnlySpan<byte> entryPointUtf8)
    {
        var sourceBytes = Encoding.ASCII.GetBytes(HlslSource);
        var entryNullTerminated = new byte[entryPointUtf8.Length + 1];
        entryPointUtf8.CopyTo(entryNullTerminated);
        var targetProfile = "cs_5_0\0"u8;

        ID3DBlob* bytecode = null;
        ID3DBlob* errors = null;
        try
        {
            HRESULT hr;
            fixed (byte* srcPtr = sourceBytes)
            fixed (byte* entryPtr = entryNullTerminated)
            fixed (byte* targetPtr = targetProfile)
            {
                hr = DirectX.D3DCompile(
                    srcPtr,
                    (nuint)sourceBytes.Length,
                    null,
                    null,
                    null,
                    (sbyte*)entryPtr,
                    (sbyte*)targetPtr,
                    0,
                    0,
                    &bytecode,
                    &errors);
            }

            if (hr.FAILED || bytecode == null)
            {
                var errorText = errors != null && errors->GetBufferPointer() != null
                    ? new string((sbyte*)errors->GetBufferPointer()).Trim()
                    : "unknown error";
                throw new InvalidOperationException(
                    $"D3DCompile failed for {Encoding.ASCII.GetString(entryPointUtf8)} (0x{(uint)hr.Value:X8}): {errorText}");
            }

            ID3D11ComputeShader* shader = null;
            ThrowIfFailed(
                activeDevice->CreateComputeShader(
                    bytecode->GetBufferPointer(),
                    bytecode->GetBufferSize(),
                    null,
                    &shader),
                $"CreateComputeShader({Encoding.ASCII.GetString(entryPointUtf8)})");
            return shader;
        }
        finally
        {
            if (errors != null)
                errors->Release();
            if (bytecode != null)
                bytecode->Release();
        }
    }

    private static DXGI_FORMAT ToCaptureTextureFormat(DXGI_FORMAT format) => format switch
    {
        DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM or DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB =>
            DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_TYPELESS,
        DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM or DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM_SRGB =>
            DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_TYPELESS,
        _ => format,
    };

    private static DXGI_FORMAT ToCaptureSrvFormat(DXGI_FORMAT format) => format switch
    {
        DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM or
        DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB or
        DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_TYPELESS =>
            DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
        DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM or
        DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM_SRGB or
        DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_TYPELESS =>
            DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
        _ => format,
    };

    private static void ThrowIfFailed(HRESULT hr, string operation)
    {
        if (hr.FAILED)
            throw new InvalidOperationException($"{operation} failed with HRESULT 0x{(uint)hr.Value:X8}.");
    }

    private void Fault(string message, Exception ex)
    {
        permanentlyFaulted = true;
        hasValidBlurredFrame = false;
        LastError = $"{message}: {ex.Message}";
        Plugin.Log.Error(ex, "WindowBlurRenderer failed: {Message}", message);
    }
}
