using System.Drawing;
using HizliBaglan.Core.Protocol;

namespace HizliBaglan.Client.Capture;

public readonly record struct CaptureResult(bool Captured, bool RequiresFallback, int Width, int Height, int Stride);

public interface IScreenCapturer : IDisposable
{
    string EngineName { get; }
    int MonitorCount { get; }
    IReadOnlyList<MonitorInfo> GetMonitors();
    Rectangle GetMonitorBounds(int monitorIndex);
    CaptureResult Capture(int monitorIndex, ref byte[] bgraBuffer, int timeoutMs);
}
