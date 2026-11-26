using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CylWin;

/// <summary>
/// Volume geral e volume por app pelo Core Audio do Windows (interop COM próprio,
/// sem biblioteca extra). Só é criado quando o usuário mexe no som pela primeira vez.
/// </summary>
public sealed class AudioCore
{
    private static Guid _ctx = Guid.Empty;
    private readonly IMMDeviceEnumerator _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
    private IAudioEndpointVolume? _endpoint;
    private DateTime _endpointAt = DateTime.MinValue;

    /// <summary>Volume geral, de 0 a 100. Null se não houver saída de som.</summary>
    public int? MasterVolume
    {
        get
        {
            try { return Endpoint() is { } e ? Scalar(e) : null; }
            catch { _endpoint = null; return null; }
        }
        set
        {
            try { Endpoint()?.SetMasterVolumeLevelScalar(Math.Clamp(value ?? 0, 0, 100) / 100f, ref _ctx); }
            catch { _endpoint = null; }
        }
    }

    public bool Muted
    {
        get
        {
            try { if (Endpoint() is not { } e) return false; e.GetMute(out bool m); return m; }
            catch { _endpoint = null; return false; }
        }
        set
        {
            try { Endpoint()?.SetMute(value, ref _ctx); }
            catch { _endpoint = null; }
        }
    }

    private static int Scalar(IAudioEndpointVolume e)
    {
        e.GetMasterVolumeLevelScalar(out float v);
        return (int)Math.Round(v * 100);
    }

    /// <summary>A saída padrão; é buscada de novo a cada 5 s, caso o usuário troque fone/caixa.</summary>
    private IAudioEndpointVolume? Endpoint()
    {
        if (_endpoint is not null && (DateTime.UtcNow - _endpointAt).TotalSeconds < 5) return _endpoint;
        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out var device) != 0) return _endpoint = null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, 1 /*CLSCTX_INPROC_SERVER*/, IntPtr.Zero, out object o);
            _endpoint = (IAudioEndpointVolume)o;
            _endpointAt = DateTime.UtcNow;
        }
        catch { _endpoint = null; }
        return _endpoint;
    }

    /// <summary>Os apps com sessão de som na saída padrão, agrupados por processo.</summary>
    public List<AppVolume> Apps()
    {
        var list = new Dictionary<string, AppVolume>();
        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(0, 1, out var device) != 0) return new();
            var iid = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref iid, 1, IntPtr.Zero, out object o);
            var manager = (IAudioSessionManager2)o;
            manager.GetSessionEnumerator(out var sessions);
            sessions.GetCount(out int count);

            for (int i = 0; i < count; i++)
            {
                sessions.GetSession(i, out var s);
                s.GetState(out int state);
                if (state == 2) continue; // expirada

                bool system = s.IsSystemSoundsSession() == 0;
                s.GetProcessId(out uint pid);
                string key = system ? "system" : pid.ToString();
                var vol = (ISimpleAudioVolume)s;

                if (!list.TryGetValue(key, out var app))
                {
                    var (name, path) = system ? ("Sons do sistema", null) : ProcessInfo(pid);
                    app = new AppVolume(key, name, path, system);
                    list[key] = app;
                }
                app.Sessions.Add(vol);
                app.Active |= state == 1;
            }
        }
        catch { }

        return list.Values
            .OrderBy(a => a.IsSystem)
            .ThenByDescending(a => a.Active)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static (string name, string? path) ProcessInfo(uint pid)
    {
        string? path = Native.ProcessPath(pid);
        string name = "";
        if (path is not null)
        {
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription ?? ""; } catch { }
            if (name.Length == 0) name = System.IO.Path.GetFileNameWithoutExtension(path);
        }
        if (name.Length == 0)
        {
            try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { name = $"App {pid}"; }
        }
        return (name, path);
    }

    // ---------------- COM ----------------

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float levelDb, ref Guid ctx);
        void SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        void GetMasterVolumeLevel(out float levelDb);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float levelDb, ref Guid ctx);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid ctx);
        void GetChannelVolumeLevel(uint channel, out float levelDb);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        void GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        void GetState(out int state);
        void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid ctx);
        void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        void SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid ctx);
        void GetGroupingParam(out Guid param);
        void SetGroupingParam(ref Guid param, ref Guid ctx);
        void RegisterAudioSessionNotification(IntPtr events);
        void UnregisterAudioSessionNotification(IntPtr events);
        // IAudioSessionControl2
        void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        void SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, ref Guid ctx);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Um app no mixer. Pode ter várias sessões (ex.: abas do navegador).</summary>
    public sealed class AppVolume
    {
        internal readonly List<ISimpleAudioVolume> Sessions = new();

        public AppVolume(string key, string name, string? path, bool isSystem)
        {
            Key = key; Name = name; Path = path; IsSystem = isSystem;
        }

        public string Key { get; }
        public string Name { get; }
        public string? Path { get; }
        public bool IsSystem { get; }
        public bool Active { get; internal set; }

        public int Volume
        {
            get
            {
                try { Sessions[0].GetMasterVolume(out float v); return (int)Math.Round(v * 100); }
                catch { return 0; }
            }
            set
            {
                foreach (var s in Sessions)
                    try { s.SetMasterVolume(Math.Clamp(value, 0, 100) / 100f, ref _ctx); } catch { }
            }
        }

        public bool Muted
        {
            get
            {
                try { Sessions[0].GetMute(out bool m); return m; }
                catch { return false; }
            }
            set
            {
                foreach (var s in Sessions)
                    try { s.SetMute(value, ref _ctx); } catch { }
            }
        }
    }
}
