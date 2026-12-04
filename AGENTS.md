# AtoRemoteSupport (`HizliBaglan`) — Geliştirici Notları

## Proje Özeti
`AtoRemoteSupport` (`HizliBaglan.sln`), .NET 8 üzerinde geliştirilen hafif Windows uzak bağlantı ve teknik destek sistemidir. **ID/Şifre** ile bağlantının yanı sıra **İzinsiz Direkt Servis Çağrısı** ve **Cloudflare Zero Trust Tüneli** destekler.

- **GitHub:** https://github.com/har96un/AtoRemoteSupport (Private)
- **Yerel Dizin (Ev PC):** `C:\Users\harun\.gemini\antigravity\scratch\HizliBaglan`
- **Yerel Dizin (İş PC):** `C:\Users\Harun.SIMSEK\.gemini\antigravity\scratch\HizliBaglan`

---

## Mimari (4 Proje + Testler) — v1.1.0
- `src/HizliBaglan.Core`: Binary WebSocket protokolü (`PacketType`, `PacketCodec`, `ChatMessage`, `ScreenNudge`, `DirectDownloadMultiRequest`, `TransferBatchInfo`, `TransferBatchComplete`), `RelayServer` (`/health`, `/ws`, `/update/manifest.json`, `/update/files/*`), `MouseArbitrator`, `TransferPathHelper` (otomatik yeniden adlandırma, hız biçimlendirme, güvenli temp temizliği), `UpdateService` (SemVer + SHA-256 + `.cmd` güncelleme), PBKDF2-SHA256 + HMAC-SHA256 challenge-response ve path-traversal koruması (`AuthCrypto`), `TileDiffer`, `SingleInstanceGuard`.
- `src/HizliBaglan.Client` (`AtoRemoteSupport.exe`): DXGI (`Vortice.DXGI` / `Vortice.Direct3D11`) + GDI hibrit ekran yakalama, `TileEncoder` (Solid/JPEG/Deflate), `NativeInput`, `ClipboardMonitor`, `HostFileManager` (oturum bazlı temp temizliği + toplu indirme + oto-yeniden adlandırma), `HostAgent`, `ClientMainForm`, `ChatForm` (otomatik öne gelme + MSN tarzı titretme/PCM ses), `UpdateDialog`, `server.json` desteği.
- `src/HizliBaglan.Technician` (`AtoRemoteSupport.Panel.exe`): Dahili Relay sunucusu, Sabit/Hızlı `CloudflareTunnelRunner` (DPAPI şifreli token), kayıtlı cihazlar (DPAPI), canlı servis çağrıları, `RemoteViewerForm` (fare deduplikasyonu + `Sadece İzle` + `Sohbet` + `⚡ Titret` + canlı hız/iptal aktarım çubuğu), `ChatForm`, `FileManagerForm` (bağımsız pencere, çoklu indirme, klasör gönderme, sürükle-bırak, canlı hız/iptal).
- `src/HizliBaglan.Relay` (`AtoRemoteSupport.Relay.exe` + `Dockerfile`): Bağımsız 7/24 relay ve güncelleme sunucusu (`/health`, `/ws`, `/update/*`).
- `tests/HizliBaglan.Tests` (xUnit): `CryptoAndProtocolTests`, `RelayEndToEndTests`, `SingleInstanceGuardTests`, `TileDifferTests`, `MouseArbitratorTests`, `UpdateServiceTests`, `TransferHelpersAndProtocolTests` (35 test).

---

## Yapılanlar (Tamamlananlar)
- Uçtan uca WebSocket relay mimarisi, 9 haneli sabit cihaz ID, dinamik/sabit şifre ve PBKDF2 + HMAC kimlik doğrulama
- DXGI + GDI hibrit ekran yakalama ve tile-tabanlı fark/sıkıştırma akışı (3 kalite ön ayarı, çoklu monitör, ölçekleme, tam ekran)
- TeamViewer tarzı fare paylaşımı: `RemoteViewerForm` hareket deduplikasyonu + `MouseArbitrator` ile müşteri faresinde 1500 ms yerel öncelik + `Sadece İzle` modu; klavye iletimi, özel kısayollar (`Alt+Tab`, Görev Yöneticisi) ve takılı tuş sıfırlama
- Çift yönlü ayrı sohbet penceresi (`ChatForm`) ve teknisyenden müşteriye MSN tarzı ekran titretme (`⚡ Titret`, pencere öne getirme/sallama + sentezlenmiş PCM ses + 5 sn bekleme süresi)
- Çift yönlü metin/dosya pano senkronizasyonu (`Ctrl+C` / `Ctrl+V`), bağımsız (non-modal) `FileManagerForm` (çoklu indirme, `Klasör Gönder`, sürükle–bırak yükleme, otomatik yeniden adlandırma `dosya (1).ext`, batch bazlı `İptal`, canlı aktarım hızı, otomatik liste yenileme) ve güvenli `%TEMP%` temizliği
- Müşteri tarafından gönderilen Servis Çağrısı ile teknisyenin onay penceresi olmadan direkt bağlanması
- Dahili Relay + Sabit/Hızlı Cloudflare Zero Trust tünel entegrasyonu ve müşteri için `server.json` dışa aktarma
- Yapılandırılabilir `UpdateManifestUrl` + Relay `/update/*` uç noktası + SHA-256 doğrulamalı otomatik güncelleme (`UpdateService`)
- Tek örnek (`SingleInstanceGuard`) koruması ve 35 xUnit testi + self-contained `publish/` doğrulaması

---

## Yapılacaklar / Yol Haritası (Sonraki Adımlar)
1. **Gerçek Ağ & Sabit Tünel Testi:** `wss://remote.atocam.app/ws` üzerinden farklı ağlarda (iş/ev/mobil) gecikme, yeniden bağlanma ve Cloudflare Zero Trust / Docker VPS relay doğrulaması.
2. **Windows Servisi & UAC Desteği:** UAC pencereleri, kilit ekranı ve `Ctrl+Alt+Del` kontrolü için Windows Service (Session 0 → yüksek yetkili yakalama/girdi) ve başlangıçta otomatik açılma (System Tray).
3. **Güvenlik Sertleştirme:** `ClientConfig.FixedPassword` değerinin düz metin yerine Windows DPAPI ile şifrelenmesi; `HostAgent` üzerinde başarısız şifre deneme limiti (rate limiting); isteğe bağlı E2E oturum şifreleme (ECDH + AES-GCM).
4. **Kod İmzalama:** Üretim dağıtımı için yürütülebilir dosyaların dijital imzalanması. (Ses aktarımı kullanıcı tercihiyle kapsam dışı bırakıldı.)

---

## Derleme & Test Komutları
```powershell
dotnet build HizliBaglan.sln
dotnet test HizliBaglan.sln
```

## Güvenlik Kuralı
`relay-config.json`, `server.json`, `tech.json`, `client.json`, Cloudflare tünel token'ı veya şifreler asla Git'e eklenmez.
