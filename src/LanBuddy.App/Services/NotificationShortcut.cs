using System.Runtime.InteropServices;

namespace LanBuddy.Services;

internal static class NotificationShortcut
{
    internal static void Ensure(string shortcutPath, string appUserModelId, string executablePath, Guid activator) =>
        Marshal.ThrowExceptionForHR(LanEnsureNotificationShortcut(shortcutPath, appUserModelId, executablePath, activator.ToString("B")));

    [DllImport("LanBuddy.TrayRuntime.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern int LanEnsureNotificationShortcut(string shortcutPath, string appUserModelId, string executablePath, string activator);

    internal static void RemoveLegacy(string shortcutPath, string appUserModelId) =>
        Marshal.ThrowExceptionForHR(LanRemoveLegacyNotificationShortcut(shortcutPath, appUserModelId));

    [DllImport("LanBuddy.TrayRuntime.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern int LanRemoveLegacyNotificationShortcut(string shortcutPath, string appUserModelId);
}
