using System;
using System.Runtime.InteropServices;

namespace BattleMode.Services;

/// <summary>Reads how loud the Windows output is right now (0..1), so the visualizer follows the beat.</summary>
public sealed class OutputMeter
{
    private IMeter? _meter;

    public OutputMeter()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!;
            var devices = (IDeviceEnumerator)Activator.CreateInstance(type)!;
            devices.GetDefaultAudioEndpoint(0, 1, out var device); // speakers, multimedia
            var id = typeof(IMeter).GUID;
            device.Activate(ref id, 23, IntPtr.Zero, out var meter);
            _meter = (IMeter)meter;
        }
        catch (Exception ex) { Logger.Warn("Audio meter unavailable: " + ex.Message); }
    }

    public float Peak => _meter != null && _meter.GetPeakValue(out float peak) == 0 ? peak : 0;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        void EnumAudioEndpoints(); // unused, keeps the method order
        void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate(ref Guid id, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMeter
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
