# Catatan Rilis — Switchly 2.0.7

**Tanggal:** 2026-12-05  
**Kanal:** Rilis Publik v2.0.7 (Pemulihan otomatis lock migrasi SQLite `__EFMigrationsLock`, visibilitas HWND asinkron, *stack reserve* 8 MB untuk proses *SelfHost* CEF/V8, isolasi crash popup OAuth, dan pembersihan urutan tutup tab)  
**OS Resmi:** Windows 11 x64

## Pembaruan Utama v2.0.7

- **Perbaikan Startup *Not Responding* (`DatabaseHealthCheck` & `ShowWindowAsync`):** Switchly kini otomatis membersihkan baris kunci `__EFMigrationsLock` yang tertinggal bila proses sebelumnya berhenti paksa dan hanya menjalankan migrasi bila ada migrasi tertunda, serta memakai Win32 `ShowWindowAsync` untuk mencegah *deadlock* lintas-thread WPF/CEF.
- **Stack Proses Tab 8 MB (`0x800000`, `Set-CefStackReserve.ps1`):** `Switchly.App.exe` disetel ke *stack reserve* `8 MB` (sebelumnya bawaan .NET `1,5 MB`), menyamai `CefSharp.BrowserSubprocess.exe` dan Chrome agar situs berat (Google Flow, SeaArt, Claude, ChatGPT) tidak terkena *stack overflow* (`0xC00000FD` -> `0xFFFF7003`).
- **Oklusi & Visibilitas Tab Latar Belakang (`ShowWindowAsync` + `CalculateNativeWinOcclusion`):** Tab `HwndHost` yang tidak aktif disembunyikan lewat Win32 `ShowWindowAsync(SW_HIDE)` dan pengawasan oklusi native Chromium diaktifkan kembali tanpa membuang pekerjaan pengguna yang sedang berjalan.
- **Perbaikan Siklus Hidup Popup & Tutup Tab:** Crash pada popup OAuth (`IsPopup`) tidak lagi memunculkan banner crash di tab induk, serta `CloseTab` / `DisposeAllTabs` melepas kontrol `HwndHost` dari `BrowserContainer` sebelum men-dispose host.

## Fitur Utama

- **Isolasi Profil Penuh:** Buat, ubah, duplikasi konfigurasi, arsipkan, favoritkan, dan kelompokkan profil ke satu atau banyak grup sekaligus. Setiap profil memiliki penyimpanan cookie, sesi login, cache, bookmark, riwayat, dan unduhan yang benar-benar terpisah.
- **Antarmuka Browser-First (Tema Terang & Gelap):** Sidebar yang bisa dilipat (`Ctrl+B`), **Top Profile Strip** untuk pindah sesi aktif dalam 1 klik, **Pindah Profil Cepat (`Ctrl+Shift+K`)**, grup ruang kerja web (preset ChatGPT, Google Flow, Dola, SeaArt, atau URL kustom), pop-out jendela terpisah, multi-tab, fullscreen video HTML5, serta `Ctrl+Shift+T`.
- **Pemantauan Aktivitas & Efisiensi RAM:** Halaman **Aktivitas** khusus untuk memantau sesi berjalan, bilah peringatan memori non-intrusif di ≥ 80% RAM, kontrol **Tutup Sesi Lain / Tutup Semua**, **Auto-Sleep 30 menit** untuk sesi latar belakang yang *idle*, pemulihan crash per tab, dan dukungan layar High-DPI.
- **Impor Chrome/Edge Aman:** Deteksi profil lokal, pratinjau data, dan impor bookmark, riwayat, serta URL tab terbuka secara *read-only* tanpa menyentuh cookie/sesi browser asal.
- **Keamanan Lokal, Password Vault & Cadangan Terenkripsi:** Perlindungan berbasis enkripsi bawaan Windows, kunci aplikasi opsional dengan kata sandi utama, Password Vault terenkripsi per profil (AES-256-GCM) dengan impor CSV & autofill klik eksplisit, serta cadangan manual `.swbak` terenkripsi dengan pemulihan bertahap yang aman.

## Batasan yang Diketahui pada Rilis Beta

- **Windows 10 belum didukung secara resmi:** Rilis Beta diuji dan didukung resmi untuk Windows 11 x64.
- **Paket Beta belum bertanda tangan digital (*unsigned*):** Verifikasi integritas paket melalui `SHA256SUMS.txt`. Sertifikat tanda tangan digital (*code-signing*) akan disertakan sebelum rilis publik penuh.
- **Fitur yang belum masuk rilis Beta:** Dukungan ekstensi browser dan jadwal backup otomatis.
- **Kepatuhan kebijakan situs web:** Switchly tidak melakukan manipulasi atau melewati kebijakan autentikasi maupun keamanan situs pihak ketiga.
