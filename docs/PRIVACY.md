# Pemberitahuan Privasi — Switchly

**Terakhir diperbarui:** 2026-12-02

## 1. Prinsip Local-First

Switchly dirancang sebagai aplikasi desktop **local-first**:
- **Mode Free tanpa pendaftaran:** Hingga 5 profil aktif (termasuk multi-tab dan jendela pop-out) berjalan 100% secara lokal dan offline tanpa membuat akun atau mengirim data ke server Switchly.
- **Telemetri NONAKTIF:** Switchly **tidak** mengirimkan telemetri, analitik penggunaan, riwayat penjelajahan, daftar profil, cookies, maupun laporan crash otomatis ke server mana pun.

## 2. Data yang Disimpan di Perangkat Anda

Seluruh data browsing dan pengaturan Anda disimpan secara lokal di akun Windows Anda (`%LOCALAPPDATA%\SwitchlyNext\`):
- `Data\switchly-next.db` — metadata profil, grup, bookmark, riwayat, unduhan, sesi tab, serta data Password Vault yang dienkripsi lokal menggunakan keamanan bawaan Windows (DPAPI) dan AES-256-GCM.
- `Data\installation.dpapi` & `Data\license.dpapi` *(opsional, hanya untuk verifikasi lisensi)* — identitas instalasi acak dan token lisensi lokal yang dienkripsi dengan keamanan akun Windows Anda.
- `Profiles\<profile-guid>\` — folder data browser Chromium yang terisolasi per profil (cookie, localStorage, IndexedDB, cache).
- `Logs\` — log diagnostik lokal yang secara default menyamarkan password, cookie, token, query string URL, dan jalur file pribadi.

## 3. Data Akun & Lisensi Opsional (Trial 7 Hari & Switchly Creator)

Jika Anda memilih masuk dengan akun untuk mengaktifkan **Trial Creator 7 Hari Gratis** atau membeli paket **Switchly Creator** (Bulanan Rp 20.000, Tahunan Rp 150.000, atau Permanen Rp 350.000), data minimal berikut diproses oleh server lisensi Switchly (`https://api.switchly.site`):
- **Alamat email** (untuk verifikasi kode OTP 6 digit dan kepemilikan lisensi).
- **Identitas instalasi satu arah (`installation_hash` — SHA-256 dari `InstallationId` acak)** untuk menghitung batas maksimal perangkat aktif (2 PC Windows pada paket Bulanan/Tahunan, atau mengunci 1 instalasi Windows pada paket Permanen).
- **Hash perangkat satu arah (`hardware_hash` — SHA-256 satu arah)** khusus saat memeriksa/mengklaim Trial 7 Hari Gratis agar trial gratis tidak disalahgunakan berulang kali. Nilai ini disimpan dalam bentuk hash satu arah dan tidak dapat dibalik menjadi informasi pribadi.
- **Status transaksi pembayaran** dari penyedia pembayaran (Midtrans) — Switchly tidak pernah melihat atau menyimpan nomor kartu kredit/PIN rekening Anda.
- **Yang TIDAK pernah dikirim ke server:** daftar profil, URL yang dikunjungi, cookie, riwayat browsing, bookmark, isi Password Vault, maupun file backup Anda.

## 4. Impor Browser & Backup Terenkripsi

- **Impor Chrome/Edge:** Hanya membaca secara *read-only* bookmark, riwayat, dan URL tab terbuka. Cookie dan sesi login browser sumber **tidak pernah** diimpor. Impor password hanya dilakukan jika Anda secara eksplisit memilih file CSV untuk dimasukkan ke Password Vault terenkripsi.
- **Backup Terenkripsi:** File backup manual dienkripsi secara lokal menggunakan passphrase pilihan Anda. Pengelola Switchly tidak memiliki salinan passphrase dan tidak dapat memulihkan backup jika passphrase hilang.

## 5. Penghapusan Data

- Menghapus profil di dalam aplikasi akan menghapus metadata serta folder data browser profil tersebut secara permanen setelah sesi ditutup.
- **Installer Standar / Portable ZIP:** Menghapus aplikasi (*uninstall*) **tidak** otomatis menghapus `%LOCALAPPDATA%\SwitchlyNext\` agar data profil tidak hilang saat pembaruan. Untuk menghapus seluruh data lokal secara permanen, hapus folder `%LOCALAPPDATA%\SwitchlyNext\` secara manual setelah menutup Switchly.
- **Paket Microsoft Store (MSIX):** Berdasarkan perilaku standar kontainer aplikasi Windows Store, menghapus instalasi (*uninstall*) aplikasi Microsoft Store akan **ikut menghapus folder data lokal tervirtualisasi milik paket tersebut**. Pastikan Anda mengekspor cadangan terenkripsi (`.swbak`) terlebih dahulu sebelum meng-uninstall versi Microsoft Store jika ingin menyimpan data profil dan Password Vault Anda.
