using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace CylWin;

/// <summary>Uma notificação da Central de Ações.</summary>
public sealed class CylNotification
{
    public uint Id { get; init; }
    public string App { get; init; } = "";
    public string Aumid { get; init; } = "";
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public DateTime When { get; init; }
    public ImageSource? Icon { get; set; }
}

/// <summary>
/// Lê as notificações que estão na Central de Ações pela API do próprio Windows
/// (UserNotificationListener). Funciona sem pacote no Windows 10 19045 (testado aqui).
/// Na primeira vez o Windows pode perguntar se o Cyl Win pode ler as notificações.
/// </summary>
public sealed class WinNotifications
{
    private readonly UserNotificationListener _listener = UserNotificationListener.Current;
    private readonly Dictionary<string, ImageSource?> _icons = new();
    private bool? _allowed;

    public bool Allowed => _allowed == true;

    public async Task<List<CylNotification>> GetAsync(bool withIcons)
    {
        try
        {
            if (_allowed is null)
                _allowed = await _listener.RequestAccessAsync() == UserNotificationListenerAccessStatus.Allowed;
            if (_allowed != true) return new();

            var list = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            var result = new List<CylNotification>();
            foreach (var n in list.OrderByDescending(n => n.CreationTime))
            {
                var texts = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements()
                    .Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new();
                string app = n.AppInfo?.DisplayInfo?.DisplayName ?? "App";
                string aumid = "";
                try { aumid = n.AppInfo?.AppUserModelId ?? ""; } catch { }

                var item = new CylNotification
                {
                    Id = n.Id,
                    App = app,
                    Aumid = aumid,
                    Title = texts.FirstOrDefault() ?? app,
                    Body = string.Join("\n", texts.Skip(1)),
                    When = n.CreationTime.LocalDateTime,
                };
                if (withIcons) item.Icon = await IconAsync(n, aumid);
                result.Add(item);
            }
            return result;
        }
        catch { return new(); }
    }

    public async Task<int> CountAsync()
    {
        try
        {
            if (_allowed != true) return 0; // não pergunta a permissão só para contar
            return (await _listener.GetNotificationsAsync(NotificationKinds.Toast)).Count;
        }
        catch { return 0; }
    }

    public void Remove(uint id)
    {
        try { _listener.RemoveNotification(id); } catch { }
    }

    public void ClearAll()
    {
        try { _listener.ClearNotifications(); } catch { }
    }

    /// <summary>Abre o app que mandou a notificação (pelo AUMID, como o menu Iniciar faz).</summary>
    public static void Open(CylNotification n)
    {
        try
        {
            if (n.Aumid.Length > 0)
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{n.Aumid}") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("ms-actioncenter:") { UseShellExecute = true });
        }
        catch { }
    }

    /// <summary>Logo do app em 32 px (mostrado em 16), guardado por app para não ler de novo.</summary>
    private async Task<ImageSource?> IconAsync(UserNotification n, string key)
    {
        if (_icons.TryGetValue(key, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var logo = n.AppInfo?.DisplayInfo?.GetLogo(new Windows.Foundation.Size(32, 32));
            if (logo is not null)
            {
                using var ras = await logo.OpenReadAsync();
                using var s = ras.AsStreamForRead();
                var mem = new MemoryStream();
                await s.CopyToAsync(mem);
                mem.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 32;
                bmp.StreamSource = mem;
                bmp.EndInit();
                bmp.Freeze();
                img = bmp;
            }
        }
        catch { }
        _icons[key] = img;
        return img;
    }
}
