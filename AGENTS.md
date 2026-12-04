# AtoRemoteSupport (`HizliBaglan`) — Geliştirici Notları

## Proje Özeti
`AtoRemoteSupport` (`HizliBaglan.sln`), .NET 8 üzerinde geliştirilen hafif Windows uzak bağlantı ve teknik destek sistemidir. **ID/Şifre** ile bağlantının yanı sıra **İzinsiz Direkt Servis Çağrısı** ve **Cloudflare Zero Trust Tüneli** destekler.

- **GitHub:** https://github.com/har96un/AtoRemoteSupport (Private)
- **Yerel Dizin (Ev PC):** `C:\Users\harun\.gemini\antigravity\scratch\HizliBaglan`
- **Yerel Dizin (İş PC):** `C:\Users\Harun.SIMSEK\.gemini\antigravity\scratch\HizliBaglan`

---

## Mimari (4 Proje + Testler) — v1.1.0
- `src/HizliBaglan.Core`: Binary WebSocket protokolü (`PacketType`, `PacketCodec`, `ChatMessage`, `ScreenNudge`, `DirectDownloadMultiRequest`, `TransferBatchInfo`, `TransferBatchComplete`), `RelayServer` (`/health`, `/ws`, `/update/manifest.json`, `/update/files/*`), `MouseArbitrator`, `TransferPathHelper` (otomatik yeniden adlandırma, hız biçimlendirme, güvenli temp temizliği), `EmbeddedConfigTrailer` (tek dosya `.exe` gömülü yapılandırma damgalama & müşteri `.zip` paketleme), `UpdateService` (SemVer + SHA-256 + `.cmd` güncelleme), PBKDF2-SHA256 + HMAC-SHA256 challenge-response ve path-traversal koruması (`AuthCrypto`), `TileDiffer`, `SingleInstanceGuard`.
- `src/HizliBaglan.Client` (`AtoRemoteSupport.exe`): AnyDesk tarzı hibrit QuickSupport + yerleşik kurulum (`ClientInstaller`, `WindowsServiceHost` `AtoRemoteSupportService`, `DesktopHelper` ile UAC/`Winlogon` masaüstü geçişi, `SessionSingleInstance` yetki-arası tek örnek), DXGI + GDI hibrit ekran yakalama, `TileEncoder`, `NativeInput`, `ClipboardMonitor`, `HostFileManager`, `HostAgent`, `ClientMainForm`, `ChatForm`, `UpdateDialog`, gömülü trailer + `server.json` desteği.
- `src/HizliBaglan.Technician` (`AtoRemoteSupport.Panel.exe`): Dahili Relay sunucusu, Sabit/Hızlı `CloudflareTunnelRunner`, `CustomerPackageDialog` (`Müşteri Paketi` oluşturucu — tek `.exe` veya `.zip`), kayıtlı cihazlar (DPAPI), canlı servis çağrıları, `RemoteViewerForm`, `ChatForm`, `FileManagerForm`.
- `src/HizliBaglan.Relay` (`AtoRemoteSupport.Relay.exe` + `Dockerfile`): Bağımsız 7/24 relay ve güncelleme sunucusu (`/health`, `/ws`, `/update/*`).
- `tests/HizliBaglan.Tests` (xUnit): `CryptoAndProtocolTests`, `RelayEndToEndTests`, `SingleInstanceGuardTests`, `TileDifferTests`, `MouseArbitratorTests`, `UpdateServiceTests`, `TransferHelpersAndProtocolTests`, `PackagingAndInstallerTests` (40 test).

---

## Yapılanlar (Tamamlananlar)
- Uçtan uca WebSocket relay mimarisi, 9 haneli sabit cihaz ID, dinamik/sabit şifre ve PBKDF2 + HMAC kimlik doğrulama
- AnyDesk tarzı hibrit müşteri dağıtımı: Tek sıkıştırılmış QuickSupport `.exe` (**~68.88 MB**), tek tıkla **"Bu Bilgisayara Kur (Servis + UAC)"** / **"Kaldır"** (`Program Files`, `ProgramData` yapılandırma göçü, `AtoRemoteSupportService` Session 0 → Console launcher, `OpenInputDesktop` ile UAC/`Winlogon` ekran yakalama & girdi, kısayollar, Program Ekle/Kaldır kaydı)
- Teknisyen Paneli **`Müşteri Paketi`** oluşturucu (`CustomerPackageDialog` ile tek damgalı `AtoRemoteSupport-Musteri.exe` veya `server.json` + `KULLANIM.txt` içeren `.zip`) ve `scripts/publish-release.ps1` sıkıştırılmış tek-dosya dağıtım betiği
- DXGI + GDI hibrit ekran yakalama ve tile-tabanlı fark/sıkıştırma akışı (3 kalite ön ayarı, çoklu monitör, ölçekleme, tam ekran)
- TeamViewer tarzı fare paylaşımı: `RemoteViewerForm` hareket deduplikasyonu + `MouseArbitrator` ile müşteri faresinde 1500 ms yerel öncelik + `Sadece İzle` modu; klavye iletimi, özel kısayollar (`Alt+Tab`, Görev Yöneticisi) ve takılı tuş sıfırlama
- Çift yönlü ayrı sohbet penceresi (`ChatForm`) ve teknisyenden müşteriye MSN tarzı ekran titretme (`⚡ Titret`, pencere öne getirme/sallama + sentezlenmiş PCM ses + 5 sn bekleme süresi)
- Çift yönlü metin/dosya pano senkronizasyonu (`Ctrl+C` / `Ctrl+V`), bağımsız (non-modal) `FileManagerForm` (çoklu indirme, `Klasör Gönder`, sürükle–bırak yükleme, otomatik yeniden adlandırma `dosya (1).ext`, batch bazlı `İptal`, canlı aktarım hızı, otomatik liste yenileme) ve güvenli `%TEMP%` temizliği
- Müşteri tarafından gönderilen Servis Çağrısı ile teknisyenin onay penceresi olmadan direkt bağlanması
- Dahili Relay + Sabit/Hızlı Cloudflare Zero Trust tünel entegrasyonu ve müşteri için `server.json` dışa aktarma
- Yapılandırılabilir `UpdateManifestUrl` + Relay `/update/*` uç noktası + SHA-256 doğrulamalı otomatik güncelleme (`UpdateService`)
- Tek örnek (`SingleInstanceGuard` / `SessionSingleInstance`) koruması ve 40 xUnit testi + sıkıştırılmış self-contained `publish/` doğrulaması

---

## Yapılacaklar / Yol Haritası (Sonraki Adımlar)
1. **Gerçek Ağ & Sabit Tünel Testi:** `wss://remote.atocam.app/ws` üzerinden farklı ağlarda (iş/ev/mobil) gecikme, yeniden bağlanma, Cloudflare Zero Trust / Docker VPS relay ve canlı makinede UAC/Windows Service saha doğrulaması.
2. **Güvenlik Sertleştirme:** `ClientConfig.FixedPassword` değerinin düz metin yerine Windows DPAPI ile şifrelenmesi; `HostAgent` üzerinde başarısız şifre deneme limiti (rate limiting); isteğe bağlı E2E oturum şifreleme (ECDH + AES-GCM).
3. **Kod İmzalama:** Üretim dağıtımı için yürütülebilir dosyaların dijital imzalanması (`signtool`). (Ses aktarımı kullanıcı tercihiyle kapsam dışı bırakıldı.)

---

## Derleme & Test Komutları
```powershell
dotnet build HizliBaglan.sln
dotnet test HizliBaglan.sln
```

## Güvenlik Kuralı
`relay-config.json`, `server.json`, `tech.json`, `client.json`, Cloudflare tünel token'ı veya şifreler asla Git'e eklenmez.
