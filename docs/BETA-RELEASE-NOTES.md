# Catatan Rilis — Switchly 2.0.5

**Tanggal:** 2026-12-04  
**Kanal:** Rilis Publik v2.0.5 (Perbaikan kompatibilitas manifest Windows 10/11 untuk akselerasi GPU DirectComposition, buka banyak tab layaknya browser native, perlindungan pekerjaan aktif tanpa auto-refresh, dan privasi log `ADR-007`)  
**OS Resmi:** Windows 11 x64

## Pembaruan Utama v2.0.5

- **Perbaikan Akar Masalah Crash GPU & Tambah Tab (`app.manifest` `<supportedOS>`):** Menambahkan deklarasi kompatibilitas Windows 10/11 pada manifest aplikasi agar Windows tidak memblokir jendela D3D *DirectComposition* milik Chromium GPU process (`ui/gl/child_window_win.cc`), menghilangkan *GPU ContextLost* yang memicu renderer tab crash (`0xFFFF7003`) saat membuka tab baru atau situs berat.
- **Kebebasan Membuka Banyak Tab Layaknya Browser Native:** Melepas batasan buatan `renderer-process-limit=6` sehingga Chromium dapat mengisolasi heap tiap tab secara proporsional sesuai kapasitas RAM, sambil tetap menidurkan rendering tab latar belakang lewat `WasHidden`.
- **Rendering `CefSharp.Wpf.HwndHost`, Anti Auto-Refresh, & Privasi Log:** Permukaan browser Win32 native berakselerasi GPU, tidak pernah memuat ulang tab aktif secara otomatis saat crash, dan menonaktifkan log URL mentah `VERBOSE1` pada build Release.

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
