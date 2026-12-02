using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Switchly.Application.Entitlements;
using Switchly.Domain.Entitlements;

namespace Switchly.App.Views;

public partial class LicenseAccountDialog : Window
{
    private readonly LicenseAccountService _accountService;
    private readonly string? _initialReason;
    private bool _isBusy;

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
        string DisplayLabel,
        string LastSeenDisplay,
        bool IsCurrentSession,
        bool CanDeactivate,
        string ActionButtonText);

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
        RefreshLicenseButton.IsEnabled = canCallApi;
        SignOutButton.IsEnabled = !busy;
    }

    private void RefreshUiState()
    {
        var snapshot = _accountService.GetSnapshot();
        var stored = _accountService.GetStoredState();

        PlanBadgeText.Text = snapshot.DisplayBadge;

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

        if (isSignedIn && stored is not null)
        {
            SignedInEmailText.Text = string.IsNullOrWhiteSpace(stored.AccountEmail)
                ? $"Akun Switchly ({_accountService.GetDeviceLabel()})"
                : stored.AccountEmail;

            switch (snapshot.ActiveTier)
            {
                case SubscriptionTier.ProPerpetual:
                    AccountSubtitleText.Text = "Creator Permanen aktif — profil tanpa batas & berjalan offline di instalasi Windows ini.";
                    LicenseExpiryText.Text = "Creator Permanen • Aktif selamanya pada instalasi Windows PC ini (terkunci 1 Windows)";
                    break;

                case SubscriptionTier.TrialPro:
                    AccountSubtitleText.Text = "Trial Creator 7 Hari aktif — nikmati profil tanpa batas & pilih paket Creator kapan saja.";
                    LicenseExpiryText.Text = snapshot.ExpiresAtUtc is { } trialExp
                        ? $"Trial Creator 7 Hari • Aktif hingga {trialExp.ToLocalTime():dd MMM yyyy HH:mm}"
                        : "Trial Creator 7 Hari • Aktif";
                    break;

                case SubscriptionTier.Pro:
                case SubscriptionTier.ProSubscription:
                    AccountSubtitleText.Text = "Switchly Creator aktif — profil tanpa batas & tetap berjalan saat offline.";
                    LicenseExpiryText.Text = snapshot.ExpiresAtUtc is { } exp
                        ? $"Switchly Creator • Masa aktif langganan hingga {exp.ToLocalTime():dd MMM yyyy HH:mm}"
                        : "Switchly Creator • Aktif";
                    break;

                default:
                    AccountSubtitleText.Text = "Masuk sebagai akun Free. Klaim Trial 7 Hari atau pilih paket Creator di bawah.";
                    LicenseExpiryText.Text = "Paket Free (Maks. 5 Profil Aktif) • Belum ada lisensi Creator aktif di PC ini";
                    break;
            }
        }
        else
        {
            AccountSubtitleText.Text = "Mode Free (maks. 5 profil aktif) berjalan 100% lokal tanpa login.";
        }
    }

    private async Task LoadSignedInStateAsync()
    {
        var stored = _accountService.GetStoredState();
        if (stored is null || string.IsNullOrWhiteSpace(stored.SessionToken) || !_accountService.IsBackendConfigured)
        {
            DevicesItemsControl.ItemsSource = null;
            DevicesEmptyText.Visibility = Visibility.Visible;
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

            TrialOfferCard.Visibility = trialTask.Result && _accountService.GetSnapshot().ActiveTier == SubscriptionTier.Free
                ? Visibility.Visible
                : Visibility.Collapsed;

            var rows = devicesTask.Result
                .Select(d => new DeviceRowViewModel(
                    d.Id,
                    d.IsCurrentSession ? $"{d.DeviceLabel} (Perangkat ini)" : d.DeviceLabel,
                    d.IsLockedPermanent
                        ? $"Terikat permanen pada Windows ini • Aktif {d.LastSeenUtc.ToLocalTime():dd MMM yyyy HH:mm}"
                        : $"Terakhir aktif: {d.LastSeenUtc.ToLocalTime():dd MMM yyyy HH:mm}",
                    d.IsCurrentSession,
                    CanDeactivate: !d.IsLockedPermanent,
                    ActionButtonText: d.IsLockedPermanent ? "Terkunci Permanen" : "Nonaktifkan"))
                .ToList();

            DevicesItemsControl.ItemsSource = rows;
            DevicesEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            DevicesItemsControl.ItemsSource = null;
            DevicesEmptyText.Visibility = Visibility.Visible;
        }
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
            StatusText.Text = result.Message ?? (result.Succeeded ? "Kode OTP terkirim." : "Gagal mengirim OTP.");
            if (result.Succeeded)
            {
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
        StatusText.Text = "Memverifikasi kode OTP & memeriksa lisensi Creator...";
        try
        {
            var result = await _accountService.VerifyOtpAndActivateAsync(email, code);
            StatusText.Text = result.Succeeded
                ? (result.StatusMessage ?? "Berhasil masuk! Status lisensi diperbarui.")
                : (result.ErrorMessage ?? "Verifikasi OTP gagal.");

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
            "Lanjutkan ke pembayaran Midtrans untuk Paket Permanen?",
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
        StatusText.Text = "Membuat halaman pembayaran Midtrans (QRIS / Virtual Account / E-Wallet)...";
        try
        {
            var result = await _accountService.StartCheckoutAsync(cadence);
            if (!result.Succeeded || string.IsNullOrWhiteSpace(result.CheckoutUrl))
            {
                StatusText.Text = result.ErrorMessage ?? "Gagal membuka halaman pembayaran.";
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = result.CheckoutUrl,
                UseShellExecute = true,
            });
            StatusText.Text = $"Halaman pembayaran Midtrans dibuka (Order {result.OrderId}). Setelah selesai bayar, klik 'Aktifkan / Perbarui Status Lisensi'.";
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
        StatusText.Text = "Memeriksa & mengaktifkan lisensi Switchly Creator...";
        try
        {
            var result = await _accountService.RefreshAsync();
            StatusText.Text = result.Succeeded
                ? (result.StatusMessage ?? "Status lisensi berhasil diperbarui.")
                : (result.ErrorMessage ?? "Gagal memperbarui status lisensi.");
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

        SetBusy(true);
        StatusText.Text = $"Menonaktifkan perangkat '{row.DisplayLabel}'...";
        try
        {
            var res = await _accountService.RevokeDeviceAsync(row.Id, row.IsCurrentSession);
            StatusText.Text = res.Message ?? (res.Succeeded ? "Perangkat dinonaktifkan." : "Gagal menonaktifkan perangkat.");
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
            OtpVerifyRow.Visibility = Visibility.Collapsed;
            OtpCodeTextBox.Clear();
            TrialOfferCard.Visibility = Visibility.Collapsed;
            DevicesItemsControl.ItemsSource = null;
            DevicesEmptyText.Visibility = Visibility.Visible;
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
