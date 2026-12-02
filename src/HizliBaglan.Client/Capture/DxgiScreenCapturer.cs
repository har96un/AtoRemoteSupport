using System.Drawing;
using System.Runtime.InteropServices;
using HizliBaglan.Core.Protocol;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace HizliBaglan.Client.Capture;

public sealed class DxgiScreenCapturer : IScreenCapturer
{
    private sealed record OutputSlot(
        int Index,
        IDXGIAdapter1 Adapter,
        IDXGIOutput1 Output1,
        Rectangle Bounds,
        string Name,
        bool IsPrimary);

    private readonly List<OutputSlot> _slots = [];
    private IDXGIFactory1? _factory;
    private int _activeSlot = -1;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _stagingTexture;
    private int _width;
    private int _height;
    private bool _hasLastFrame;

    public string EngineName => "DXGI";

    public int MonitorCount => _slots.Count;

    public DxgiScreenCapturer()
    {
        InitializeOutputs();
    }

    private void InitializeOutputs()
    {
        _factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        var screens = Screen.AllScreens;
        int idx = 0;

        for (uint a = 0; _factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            bool keepAdapter = false;
            for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
            {
                var desc = output.Description;
                var bounds = new Rectangle(
                    desc.DesktopCoordinates.Left,
                    desc.DesktopCoordinates.Top,
                    desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left,
                    desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top);

                bool isPrimary = screens.Any(s => s.Primary && s.Bounds == bounds);
                var output1 = output.QueryInterface<IDXGIOutput1>();
                output.Dispose();

                _slots.Add(new OutputSlot(
                    idx++,
                    adapter,
                    output1,
                    bounds,
                    $"Ekran {idx} ({bounds.Width}x{bounds.Height})",
                    isPrimary));
                keepAdapter = true;
            }
            if (!keepAdapter) adapter.Dispose();
        }

        if (_slots.Count == 0)
            throw new InvalidOperationException("DXGI çıktısı bulunamadı.");
    }

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        return _slots
            .Select(s => new MonitorInfo(s.Index, s.Name, s.Bounds.Width, s.Bounds.Height, s.IsPrimary))
            .ToList();
    }

    public Rectangle GetMonitorBounds(int monitorIndex)
    {
        if (_slots.Count == 0) return new Rectangle(0, 0, 1920, 1080);
        int idx = Math.Clamp(monitorIndex, 0, _slots.Count - 1);
        return _slots[idx].Bounds;
    }

    public CaptureResult Capture(int monitorIndex, ref byte[] bgraBuffer, int timeoutMs)
    {
        if (_slots.Count == 0)
            return new CaptureResult(false, true, 0, 0, 0);

        int idx = Math.Clamp(monitorIndex, 0, _slots.Count - 1);
        if (_activeSlot != idx || _duplication is null)
        {
            if (!InitDuplication(idx))
                return new CaptureResult(false, true, 0, 0, 0);
        }

        var bounds = _slots[idx].Bounds;
        int stride = _width * 4;
        int needed = stride * _height;
        if (bgraBuffer.Length < needed)
            bgraBuffer = new byte[needed];

        Result res = _duplication!.AcquireNextFrame((uint)Math.Max(0, timeoutMs), out OutduplFrameInfo frameInfo, out IDXGIResource? desktopRes);
        if (res == Vortice.DXGI.ResultCode.WaitTimeout)
        {
            // No new screen image; return false to save 100% CPU unless we never captured yet
            return new CaptureResult(false, false, _width, _height, stride);
        }

        if (res.Failure)
        {
            desktopRes?.Dispose();
            if (res == Vortice.DXGI.ResultCode.AccessLost)
            {
                // Desktop switch (UAC/lock screen) -> signal fallback or re-init
                ReleaseDuplication();
                return new CaptureResult(false, true, _width, _height, stride);
            }
            return new CaptureResult(false, true, _width, _height, stride);
        }

        try
        {
            if (frameInfo.LastPresentTime > 0 || !_hasLastFrame)
            {
                using var frameTex = desktopRes!.QueryInterface<ID3D11Texture2D>();
                _context!.CopyResource(_stagingTexture!, frameTex);

                var mapped = _context.Map(_stagingTexture!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    unsafe
                    {
                        byte* srcBase = (byte*)mapped.DataPointer;
                        int srcPitch = (int)mapped.RowPitch;
                        fixed (byte* dstBase = bgraBuffer)
                        {
                            if (srcPitch == stride)
                            {
                                Buffer.MemoryCopy(srcBase, dstBase, needed, needed);
                            }
                            else
                            {
                                for (int y = 0; y < _height; y++)
                                {
                                    Buffer.MemoryCopy(srcBase + y * srcPitch, dstBase + y * stride, stride, stride);
                                }
                            }
                        }
                    }
                    _hasLastFrame = true;
                    return new CaptureResult(true, false, _width, _height, stride);
                }
                finally
                {
                    _context.Unmap(_stagingTexture!, 0);
                }
            }

            // Mouse-only update (LastPresentTime == 0): skip encoding frame so cursor never leaves ghost trails
            return new CaptureResult(false, false, _width, _height, stride);
        }
        finally
        {
            desktopRes?.Dispose();
            try { _duplication.ReleaseFrame(); } catch { }
        }
    }

    private bool InitDuplication(int slotIndex)
    {
        ReleaseDuplication();
        var slot = _slots[slotIndex];

        try
        {
            D3D11.D3D11CreateDevice(
                slot.Adapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_0, FeatureLevel.Level_10_0],
                out _device,
                out _context).CheckError();

            _duplication = slot.Output1.DuplicateOutput(_device!);
            _width = slot.Bounds.Width;
            _height = slot.Bounds.Height;

            var texDesc = new Texture2DDescription
            {
                Width = (uint)_width,
                Height = (uint)_height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None
            };
            _stagingTexture = _device!.CreateTexture2D(texDesc);
            _activeSlot = slotIndex;
            _hasLastFrame = false;
            return true;
        }
        catch
        {
            ReleaseDuplication();
            return false;
        }
    }

    private void ReleaseDuplication()
    {
        _stagingTexture?.Dispose();
        _duplication?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
        _stagingTexture = null;
        _duplication = null;
        _context = null;
        _device = null;
        _activeSlot = -1;
        _hasLastFrame = false;
    }

    public void Dispose()
    {
        ReleaseDuplication();
        foreach (var s in _slots) s.Output1.Dispose();
        foreach (var a in _slots.Select(s => s.Adapter).Distinct()) a.Dispose();
        _slots.Clear();
        _factory?.Dispose();
        _factory = null;
    }
}
