using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Switchly.Application.Entitlements;
using Switchly.Domain.Entitlements;

namespace Switchly.App.Views;

public partial class LicenseAccountDialog : Window
{
    private readonly LicenseAccountService _accountService;
    private readonly string? _initialReason;
    private bool _isBusy;
    private bool _isPlansManuallyExpanded;

    public LicenseAccountDialog(LicenseAccountService accountService, string? initialReason = null)
    {
        InitializeComponent();
        _accountService = accountService;
        _initialReason = initialReason;
        RefreshUiState();
        Loaded += async (_, _) => await LoadSignedInStateAsync();
    }

    private sealed record DeviceRowViewModel(
        Guid Id,
        string DeviceName,
        string SubtitleDisplay,
        bool IsCurrentSession,
        bool CanDeactivate,
        bool IsOtherActiveDevice,
        string ActionButtonText,
        Visibility CurrentBadgeVisibility);

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        var canCallApi = !busy && _accountService.IsBackendConfigured;
        SendOtpButton.IsEnabled = canCallApi;
        VerifyOtpButton.IsEnabled = canCallApi;
        StartTrialButton.IsEnabled = canCallApi;
        CheckoutMonthlyButton.IsEnabled = canCallApi;
        CheckoutAnnualButton.IsEnabled = canCallApi;
        CheckoutPermanentButton.IsEnabled = canCallApi;
        SyncStatusButton.IsEnabled = canCallApi;
        ConfirmPaymentButton.IsEnabled = canCallApi;
        TogglePlansButton.IsEnabled = !busy;
        SignOutButton.IsEnabled = !busy;
    }

    private Brush BrushOf(string key) => (Brush)FindResource(key);

    private void ApplyStatusPillStyle(SubscriptionTier tier)
    {
        switch (tier)
        {
            case SubscriptionTier.Pro:
            case SubscriptionTier.ProSubscription:
            case SubscriptionTier.ProPerpetual:
                PlanStatusPillBorder.Background = BrushOf("SuccessSoftBgBrush");
                PlanStatusPillBorder.BorderBrush = BrushOf("SuccessSoftBorderBrush");
                PlanBadgeText.Foreground = BrushOf("SuccessTextBrush");
                break;

            case SubscriptionTier.TrialPro:
                PlanStatusPillBorder.Background = BrushOf("AccentSoftBrush");
                PlanStatusPillBorder.BorderBrush = BrushOf("InfoSoftBorderBrush");
                PlanBadgeText.Foreground = BrushOf("AccentBrush");
                break;

            default:
                PlanStatusPillBorder.Background = BrushOf("BgAppBrush");
                PlanStatusPillBorder.BorderBrush = BrushOf("BorderStrongBrush");
                PlanBadgeText.Foreground = BrushOf("TextSecondaryBrush");
                break;
        }
    }

    private void RefreshUiState()
    {
        var snapshot = _accountService.GetSnapshot();
        var stored = _accountService.GetStoredState();

        if (!string.IsNullOrWhiteSpace(_initialReason))
        {
            InfoBanner.Visibility = Visibility.Visible;
            InfoBannerText.Text = _initialReason;
        }
        else if (!_accountService.IsBackendConfigured)
        {
            InfoBanner.Visibility = Visibility.Visible;
            InfoBannerText.Text = "Server lisensi belum dikonfigurasi pada build ini.";
        }
        else
        {
            InfoBanner.Visibility = Visibility.Collapsed;
        }

        var isSignedIn = stored is not null && !string.IsNullOrWhiteSpace(stored.SessionToken);
        LoginSection.Visibility = isSignedIn ? Visibility.Collapsed : Visibility.Visible;
        SignedInSection.Visibility = isSignedIn ? Visibility.Visible : Visibility.Collapsed;

        if (!isSignedIn || snapshot.ActiveTier != SubscriptionTier.Free)
        {
            TrialOfferCard.Visibility = Visibility.Collapsed;
        }

        SetBusy(_isBusy);

        if (!isSignedIn || stored is null)
        {
            AccountSubtitleText.Text = "Gunakan hingga 5 profil aktif secara gratis tanpa login, atau masuk untuk membuka profil tanpa batas.";
            PendingPaymentBanner.Visibility = Visibility.Collapsed;
            return;
        }

        var email = string.IsNullOrWhiteSpace(stored.AccountEmail)
            ? $"Akun Switchly ({_accountService.GetDeviceLabel()})"
            : stored.AccountEmail.Trim();

        SignedInEmailText.Text = email;
        AccountInitialText.Text = char.ToUpperInvariant(email[0]).ToString();
        PlanBadgeText.Text = snapshot.DisplayBadge;
        ApplyStatusPillStyle(snapshot.ActiveTier);

        switch (snapshot.ActiveTier)
        {
            case SubscriptionTier.ProPerpetual:
                AccountSubtitleText.Text = "Lisensi Creator Permanen aktif dan siap digunakan (termasuk saat offline).";
                AccountSubStatusText.Text = "Terkunci permanen pada instalasi Windows di PC ini";
                MetricQuotaValueText.Text = "Tanpa Batas";
                MetricExpiryValueText.Text = "Selamanya (1 Windows)";
                PlansSectionCard.Visibility = Visibility.Collapsed;
                PendingPaymentBanner.Visibility = Visibility.Collapsed;
                break;

            case SubscriptionTier.Pro:
            case SubscriptionTier.ProSubscription:
                AccountSubtitleText.Text = "Langganan Switchly Creator Anda aktif dan berjalan penuh (termasuk saat offline).";
                AccountSubStatusText.Text = "Mendukung hingga 2 perangkat Windows aktif (bisa dipindah)";
                MetricQuotaValueText.Text = "Tanpa Batas";
                MetricExpiryValueText.Text = snapshot.ExpiresAtUtc is { } exp
                    ? $"Hingga {exp.ToLocalTime():dd MMM yyyy HH:mm}"
                    : "Aktif";

                // Progressive disclosure: collapse plan cards by default when user ALREADY has active Creator
                PlansSectionCard.Visibility = Visibility.Visible;
                PlansCollapsedHeader.Visibility = Visibility.Visible;
                PlansSectionTitleText.Text = "Perpanjang Masa Aktif atau Beralih Paket";
                PlansExpandedPanel.Visibility = _isPlansManuallyExpanded ? Visibility.Visible : Visibility.Collapsed;
                PlansExpandedPanel.Margin = _isPlansManuallyExpanded ? new Thickness(0, 12, 0, 0) : new Thickness(0);
                TogglePlansButton.Content = _isPlansManuallyExpanded ? "Sembunyikan Paket ▴" : "Perpanjang / Ubah Paket ▾";
                break;

            case SubscriptionTier.TrialPro:
                AccountSubtitleText.Text = "Trial Creator 7 Hari sedang berjalan — pilih paket Creator kapan saja agar tetap tanpa batas.";
                AccountSubStatusText.Text = "Masa percobaan gratis 7 hari aktif di perangkat ini";
                MetricQuotaValueText.Text = "Tanpa Batas (Trial)";
                MetricExpiryValueText.Text = snapshot.ExpiresAtUtc is { } trialExp
                    ? $"Berakhir {trialExp.ToLocalTime():dd MMM yyyy HH:mm}"
                    : "Aktif (7 Hari)";

                PlansSectionCard.Visibility = Visibility.Visible;
                PlansCollapsedHeader.Visibility = Visibility.Collapsed;
                PlansSectionTitleText.Text = "Lanjutkan ke Switchly Creator";
                PlansExpandedPanel.Visibility = Visibility.Visible;
                PlansExpandedPanel.Margin = new Thickness(0);
                break;

            default:
                AccountSubtitleText.Text = "Klaim Trial 7 Hari Gratis atau pilih paket Creator untuk membuka profil tanpa batas.";
                AccountSubStatusText.Text = "Belum ada lisensi Creator aktif di perangkat ini";
                MetricQuotaValueText.Text = "Maks. 5 Profil Aktif";
                MetricExpiryValueText.Text = "Mode Free (Lokal)";

                PlansSectionCard.Visibility = Visibility.Visible;
                PlansCollapsedHeader.Visibility = Visibility.Collapsed;
                PlansSectionTitleText.Text = "Pilih Paket Switchly Creator";
                PlansExpandedPanel.Visibility = Visibility.Visible;
                PlansExpandedPanel.Margin = new Thickness(0);
                break;
        }
    }

    private async Task LoadSignedInStateAsync()
    {
        var stored = _accountService.GetStoredState();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SessionToken) || !_accountService.IsBackendConfigured)
        {
            DevicesItemsControl.ItemsSource = null;
            DevicesEmptyText.Visibility = Visibility.Visible;
            DevicesHintText.Visibility = Visibility.Collapsed;
            TrialOfferCard.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            var snapshot = _accountService.GetSnapshot();
            var trialTask = snapshot.ActiveTier == SubscriptionTier.Free
                ? _accountService.GetTrialEligibilityAsync()
                : Task.FromResult(false);
            var devicesTask = _accountService.ListDevicesAsync();

            await Task.WhenAll(trialTask, devicesTask);

            var latestSnapshot = _accountService.GetSnapshot();
            TrialOfferCard.Visibility = trialTask.Result && latestSnapshot.ActiveTier == SubscriptionTier.Free
                ? Visibility.Visible
                : Visibility.Collapsed;

            var devices = devicesTask.Result;
            var hasLockedPermanent = latestSnapshot.ActiveTier == SubscriptionTier.ProPerpetual || devices.Any(d => d.IsLockedPermanent);

            if (hasLockedPermanent)
            {
                DeviceQuotaBadgeText.Text = "Terkunci 1 Windows";
                DeviceQuotaPillBorder.Background = BrushOf("BgAppBrush");
                DeviceQuotaPillBorder.BorderBrush = BrushOf("BorderSubtleBrush");
                DeviceQuotaBadgeText.Foreground = BrushOf("TextSecondaryBrush");
            }
            else
            {
                DeviceQuotaBadgeText.Text = $"{devices.Count} / 2 Slot PC Terpakai";
                var isFull = devices.Count >= 2;
                DeviceQuotaPillBorder.Background = BrushOf(isFull ? "WarningSoftBgBrush" : "BgAppBrush");
                DeviceQuotaPillBorder.BorderBrush = BrushOf(isFull ? "WarningSoftBorderBrush" : "BorderSubtleBrush");
                DeviceQuotaBadgeText.Foreground = BrushOf(isFull ? "WarningSoftTextBrush" : "TextSecondaryBrush");
            }

            var rows = devices
                .OrderByDescending(d => d.IsCurrentSession)
                .ThenByDescending(d => d.LastSeenUtc)
                .Select(d =>
                {
                    var subtitle = d.IsLockedPermanent
                        ? $"Terikat permanen pada Windows ini • Aktif {d.LastSeenUtc.ToLocalTime():dd MMM yyyy HH:mm}"
                        : d.IsCurrentSession
                            ? $"Digunakan sekarang • Terakhir aktif {d.LastSeenUtc.ToLocalTime():dd MMM yyyy HH:mm}"
                            : $"Instalasi / PC lain • Terakhir aktif {d.LastSeenUtc.ToLocalTime():dd MMM yyyy HH:mm}";

                    var actionText = d.IsLockedPermanent
                        ? "Terkunci Permanen"
                        : d.IsCurrentSession
                            ? "Lepas PC Ini"
                            : "Lepas Slot";

                    return new DeviceRowViewModel(
                        Id: d.Id,
                        DeviceName: d.DeviceLabel,
                        SubtitleDisplay: subtitle,
                        IsCurrentSession: d.IsCurrentSession,
                        CanDeactivate: !d.IsLockedPermanent,
                        IsOtherActiveDevice: !d.IsLockedPermanent && !d.IsCurrentSession,
                        ActionButtonText: actionText,
                        CurrentBadgeVisibility: d.IsCurrentSession ? Visibility.Visible : Visibility.Collapsed);
                })
                .ToList();

            DevicesItemsControl.ItemsSource = rows;
            DevicesEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DevicesHintText.Visibility = rows.Any(r => r.IsOtherActiveDevice) ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            DevicesItemsControl.ItemsSource = null;
            DevicesEmptyText.Visibility = Visibility.Visible;
            DevicesHintText.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTogglePlansExpandClick(object sender, RoutedEventArgs e)
    {
        _isPlansManuallyExpanded = !_isPlansManuallyExpanded;
        RefreshUiState();
    }

    private void OnEmailBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SendOtpButton.IsEnabled)
        {
            OnSendOtpClick(sender, e);
            e.Handled = true;
        }
    }

    private void OnOtpCodeBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && VerifyOtpButton.IsEnabled)
        {
            OnVerifyOtpClick(sender, e);
            e.Handled = true;
        }
    }

    private async void OnSendOtpClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        var email = EmailTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            StatusText.Text = "Masukkan alamat email terlebih dahulu.";
            return;
        }

        SetBusy(true);
        StatusText.Text = "Mengirim kode OTP 6 digit ke email...";
        try
        {
            var result = await _accountService.RequestOtpAsync(email);
            StatusText.Text = result.Message ?? (result.Succeeded ? "Kode OTP terkirim ke email Anda." : "Gagal mengirim OTP.");
            if (result.Succeeded)
            {
                SendOtpButton.Style = (Style)FindResource(typeof(System.Windows.Controls.Button));
                SendOtpButton.Content = "Kirim Ulang";
                OtpVerifyRow.Visibility = Visibility.Visible;
                OtpCodeTextBox.Focus();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Terjadi kesalahan: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnVerifyOtpClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        var email = EmailTextBox.Text.Trim();
        var code = OtpCodeTextBox.Text.Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            StatusText.Text = "Masukkan kode OTP 6 digit angka dari email Anda.";
            return;
        }

        SetBusy(true);
        StatusText.Text = "Memverifikasi kode OTP & memeriksa status lisensi...";
        try
        {
            var result = await _accountService.VerifyOtpAndActivateAsync(email, code);
            StatusText.Text = result.Succeeded
                ? (result.StatusMessage ?? "Berhasil masuk! Status lisensi diperbarui.")
                : (result.ErrorMessage ?? "Verifikasi OTP gagal.");

            _isPlansManuallyExpanded = false;
            PendingPaymentBanner.Visibility = Visibility.Collapsed;
            RefreshUiState();
            await LoadSignedInStateAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Terjadi kesalahan: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnStartTrialClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        SetBusy(true);
        StatusText.Text = "Mengaktifkan Trial Switchly Creator 7 Hari Gratis...";
        try
        {
            var result = await _accountService.StartTrialAsync();
            StatusText.Text = result.Succeeded
                ? (result.StatusMessage ?? "Trial Creator 7 Hari Gratis aktif!")
                : (result.ErrorMessage ?? "Tidak dapat mengaktifkan Trial 7 Hari.");

            RefreshUiState();
            await LoadSignedInStateAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Terjadi kesalahan: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnCheckoutMonthlyClick(object sender, RoutedEventArgs e) => await StartCheckoutAsync("monthly");

    private async void OnCheckoutAnnualClick(object sender, RoutedEventArgs e) => await StartCheckoutAsync("annual");

    private async void OnCheckoutPermanentClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        var confirm = MessageBox.Show(
            this,
            "Paket Creator Permanen (Rp 350.000 sekali bayar) berlaku selamanya khusus untuk 1 instalasi Windows di PC ini.\n\n" +
            "Ketentuan penting:\n" +
            "• Lisensi otomatis terkunci pada instalasi Windows ini saat diaktifkan.\n" +
            "• Tidak dapat dipindahkan ke PC lain.\n" +
            "• Hangus apabila Windows rusak, diformat, atau di-install ulang.\n\n" +
            "Lanjutkan ke halaman pembayaran Midtrans?",
            "Konfirmasi Paket Creator Permanen (Rp 350.000)",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        await StartCheckoutAsync("permanent");
    }

    private async Task StartCheckoutAsync(string cadence)
    {
        if (_isBusy)
        {
            return;
        }

        SetBusy(true);
        StatusText.Text = "Membuka halaman pembayaran Midtrans di browser Anda...";
        try
        {
            var result = await _accountService.StartCheckoutAsync(cadence);
            if (!result.Succeeded || string.IsNullOrWhiteSpace(result.CheckoutUrl))
            {
                StatusText.Text = result.ErrorMessage ?? "Gagal membuka halaman pembayaran.";
                return;
            }

            if (!Uri.TryCreate(result.CheckoutUrl, UriKind.Absolute, out var checkoutUri)
                || !string.Equals(checkoutUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                StatusText.Text = "URL pembayaran tidak valid (wajib HTTPS).";
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = checkoutUri.AbsoluteUri,
                UseShellExecute = true,
            });

            PendingPaymentDetailText.Text =
                $"Order {result.OrderId} dibuka di browser. Setelah pembayaran berhasil, klik tombol di samping untuk langsung mengaktifkan.";
            PendingPaymentBanner.Visibility = Visibility.Visible;
            StatusText.Text = $"Halaman pembayaran Midtrans dibuka ({result.OrderId}).";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Tidak dapat membuka halaman pembayaran: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnRefreshLicenseClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        SetBusy(true);
        StatusText.Text = "Menyinkronkan status lisensi dari server...";
        try
        {
            var result = await _accountService.RefreshAsync();
            StatusText.Text = result.Succeeded
                ? (result.StatusMessage ?? "Status lisensi berhasil diperbarui.")
                : (result.ErrorMessage ?? "Gagal memperbarui status lisensi.");

            if (result.Succeeded && !result.IsSubscriptionInactive)
            {
                PendingPaymentBanner.Visibility = Visibility.Collapsed;
                _isPlansManuallyExpanded = false;
            }

            RefreshUiState();
            await LoadSignedInStateAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Terjadi kesalahan: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnDeactivateDeviceClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not FrameworkElement { Tag: DeviceRowViewModel row } || !row.CanDeactivate)
        {
            return;
        }

        if (row.IsCurrentSession)
        {
            var confirmCurrent = MessageBox.Show(
                this,
                "Anda memilih melepas perangkat yang SEDANG Anda gunakan sekarang.\n\n" +
                "Jika dilanjutkan, PC ini akan kembali ke mode Free (maks. 5 profil) sampai diaktifkan ulang.\n" +
                "(Tips: Jika hanya ingin menghapus entri lama, klik 'Lepas Slot' pada baris instalasi lain.)\n\n" +
                "Tetap lepas lisensi dari PC ini?",
                "Konfirmasi Lepas Perangkat Ini",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirmCurrent != MessageBoxResult.Yes)
            {
                return;
            }
        }

        SetBusy(true);
        StatusText.Text = $"Melepas perangkat '{row.DeviceName}'...";
        try
        {
            var res = await _accountService.RevokeDeviceAsync(row.Id, row.IsCurrentSession);
            StatusText.Text = res.Message ?? (res.Succeeded ? "Slot perangkat berhasil dilepas." : "Gagal melepas perangkat.");
            RefreshUiState();
            await LoadSignedInStateAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Terjadi kesalahan: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            await _accountService.SignOutAsync();
            SendOtpButton.Style = (Style)FindResource("PrimaryButtonStyle");
            SendOtpButton.Content = "Kirim Kode OTP";
            OtpVerifyRow.Visibility = Visibility.Collapsed;
            OtpCodeTextBox.Clear();
            TrialOfferCard.Visibility = Visibility.Collapsed;
            PendingPaymentBanner.Visibility = Visibility.Collapsed;
            _isPlansManuallyExpanded = false;
            DevicesItemsControl.ItemsSource = null;
            DevicesEmptyText.Visibility = Visibility.Visible;
            DevicesHintText.Visibility = Visibility.Collapsed;
            StatusText.Text = "Berhasil keluar. Semua profil lokal Anda tetap aman di perangkat ini.";
            RefreshUiState();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
