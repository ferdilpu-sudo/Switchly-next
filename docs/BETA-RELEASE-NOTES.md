# Catatan Rilis — Switchly 2.0.4

**Tanggal:** 2026-12-04  
**Kanal:** Rilis Publik v2.0.4 (Rendering native Win32 `HwndHost` berakselerasi GPU setara browser native, isolasi heap per tab, diagnostik `cef-fatal.log` + snapshot memori saat crash, serta perlindungan pekerjaan aktif tanpa auto-refresh)  
**OS Resmi:** Windows 11 x64

## Pembaruan Utama v2.0.3–v2.0.4

- **Rendering Browser Native Berakselerasi GPU (`CefSharp.Wpf.HwndHost`):** Menggantikan mode *off-screen rendering* (OSR) dengan jendela anak Win32 *native* + *swapchain* GPU DirectComposition seperti Chrome/Edge, mengurangi salinan frame memori GPU→CPU dan menjaga kelancaran saat membuat video atau media berat (mis. Google Flow, SeaArt).
- **Anti Auto-Refresh Mendadak & Diagnostik Crash Akurat:** Tab aktif tidak pernah me-refresh otomatis saat renderer berhenti, memisahkan heap renderer antar-tab situs yang sama (melepas `process-per-site`), dan mencatat `cef-fatal.log` (khusus error `FATAL`, tanpa URL browsing penuh) + `OS_MEM`/`APP_MEM` saat crash untuk mendeteksi penyebab pasti `0xFFFF7003`.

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
