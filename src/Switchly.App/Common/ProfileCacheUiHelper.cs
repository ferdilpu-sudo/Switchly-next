using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Switchly.App.ViewModels;
using Switchly.Application.Profiles;
using Switchly.Domain.Profiles;

namespace Switchly.App.Common;

/// <summary>Shared confirmation and status feedback helper for clearing per-profile HTTP/GPU caches.</summary>
internal static class ProfileCacheUiHelper
{
    public static async Task ConfirmAndClearAsync(Window? owner, BrowserProfile profile, bool reopenIfActive)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var viewModel = App.Services.GetRequiredService<WorkspaceViewModel>();
        var isActive = viewModel.IsProfileSessionActive(profile.ProfileId);

        var sessionNote = isActive
            ? (reopenIfActive
                ? "\n\nTab profil ini akan ditutup sebentar dan langsung dibuka kembali dengan cache bersih."
                : "\n\nSesi profil yang sedang aktif akan ditutup terlebih dahulu sebelum pembersihan cache.")
            : string.Empty;

        var prompt =
            $"Bersihkan cache browser (HTTP, Code Cache, GPUCache) untuk profil '{profile.Name}'?\n\n" +
            "Cookie, sesi login, password tersimpan, dan penyimpanan situs tetap aman (tidak dihapus)." +
            sessionNote;

        var confirm = owner is not null
            ? MessageBox.Show(owner, prompt, "Bersihkan Cache Profil", MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show(prompt, "Bersihkan Cache Profil", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        var result = await viewModel.ClearProfileCacheAsync(profile, reopenIfActive);
        if (result is null)
        {
            if (!string.IsNullOrWhiteSpace(viewModel.ErrorMessage))
            {
                MessageBox.Show(viewModel.ErrorMessage, "Bersihkan Cache Profil", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        var summary = result.DeletedFiles == 0 && result.SkippedLockedFiles == 0
            ? $"Cache profil '{profile.Name}' sudah bersih (0 B)."
            : $"Cache profil '{profile.Name}' dibersihkan ({FormatBytes(result.BytesFreed)} dibebaskan, {result.DeletedFiles} file dihapus). Cookie & sesi login tetap aman.";

        if (result.SkippedLockedFiles > 0)
        {
            summary += $"\n\nCatatan: {result.SkippedLockedFiles} file cache masih dipakai proses background browser dan dapat dibersihkan setelah restart Switchly.";
        }

        MessageBox.Show(summary, "Bersihkan Cache Profil", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024)
        {
            return $"{kb:0.#} KB";
        }

        double mb = kb / 1024.0;
        if (mb < 1024)
        {
            return $"{mb:0.#} MB";
        }

        return $"{mb / 1024.0:0.##} GB";
    }
}
