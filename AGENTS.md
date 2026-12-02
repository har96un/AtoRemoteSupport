# AtoRemoteSupport (`HizliBaglan`) — Geliştirici Notları

## Proje Özeti
`AtoRemoteSupport` (`HizliBaglan.sln`), .NET 8 üzerinde geliştirilen hafif Windows uzak bağlantı ve teknik destek sistemidir. **ID/Şifre** ile bağlantının yanı sıra **İzinsiz Direkt Servis Çağrısı** ve **Cloudflare Zero Trust Tüneli** destekler.

- **GitHub:** https://github.com/har96un/AtoRemoteSupport (Private)
- **Yerel Dizin (Ev PC):** `C:\Users\harun\.gemini\antigravity\scratch\HizliBaglan`

---

## Mimari (4 Proje + Testler)
- `src/HizliBaglan.Core`: Binary WebSocket protokolü (`PacketType`, `PacketCodec`), `RelayServer`, PBKDF2-SHA256 + HMAC-SHA256 challenge-response ve path-traversal koruması (`AuthCrypto`), `TileDiffer`, `SingleInstanceGuard`.
- `src/HizliBaglan.Client` (`AtoRemoteSupport.exe`): DXGI (`Vortice.DXGI` / `Vortice.Direct3D11`) + GDI hibrit ekran yakalama, `TileEncoder` (Solid/JPEG/Deflate), `NativeInput`, `ClipboardMonitor`, `HostFileManager`, `HostAgent`, `ClientMainForm`, `server.json` desteği.
- `src/HizliBaglan.Technician` (`AtoRemoteSupport.Panel.exe`): Dahili Relay sunucusu, Sabit/Hızlı `CloudflareTunnelRunner` (DPAPI şifreli token), kayıtlı cihazlar (DPAPI), canlı servis çağrıları, `RemoteViewerForm`, `FileManagerForm`.
- `src/HizliBaglan.Relay` (`AtoRemoteSupport.Relay.exe` + `Dockerfile`): Bağımsız 7/24 relay sunucusu (`/health`, `/ws`).
- `tests/HizliBaglan.Tests` (xUnit): `CryptoAndProtocolTests`, `RelayEndToEndTests`, `SingleInstanceGuardTests`, `TileDifferTests`.

---

## Yapılanlar (Tamamlananlar)
- Uçtan uca WebSocket relay mimarisi, 9 haneli sabit cihaz ID, dinamik/sabit şifre ve PBKDF2 + HMAC kimlik doğrulama
- DXGI + GDI hibrit ekran yakalama ve tile-tabanlı fark/sıkıştırma akışı (3 kalite ön ayarı, çoklu monitör, ölçekleme, tam ekran)
- Fare/klavye iletimi, özel kısayollar (`Alt+Tab`, Görev Yöneticisi) ve takılı tuş sıfırlama
- Çift yönlü metin/dosya pano senkronizasyonu (`Ctrl+C` / `Ctrl+V`), sürükle-bırak ve traversal korumalı Dosya Yöneticisi
- Müşteri tarafından gönderilen Servis Çağrısı ile teknisyenin onay penceresi olmadan direkt bağlanması
- Dahili Relay + Sabit/Hızlı Cloudflare Zero Trust tünel entegrasyonu ve müşteri için `server.json` dışa aktarma
- Tek örnek (`SingleInstanceGuard`) koruması ve xUnit test paketi

---

## Yapılacaklar / Yol Haritası (Sonraki Adımlar)
1. **Gerçek Ağ & Sabit Tünel Testi:** `wss://remote.atocam.app/ws` üzerinden farklı ağlarda (iş/ev/mobil) gecikme, yeniden bağlanma ve Cloudflare Zero Trust / Docker VPS relay doğrulaması.
2. **Windows Servisi & UAC Desteği:** UAC pencereleri, kilit ekranı ve `Ctrl+Alt+Del` kontrolü için Windows Service (Session 0 → yüksek yetkili yakalama/girdi) ve başlangıçta otomatik açılma (System Tray).
3. **Güvenlik Sertleştirme:** `ClientConfig.FixedPassword` değerinin düz metin yerine Windows DPAPI ile şifrelenmesi; `HostAgent` üzerinde başarısız şifre deneme limiti (rate limiting); isteğe bağlı E2E oturum şifreleme (ECDH + AES-GCM).
4. **UX & Ek Özellikler:** Çift yönlü sohbet (Chat), ses aktarımı (opsiyonel), otomatik güncelleme mekanizması ve kod imzalama.
5. **Derleme/Test Kontrolü:** `.NET 8 SDK` kurulu PC'de `dotnet test HizliBaglan.sln` ve self-contained `dotnet publish` komutlarının doğrulanması.

---

## Derleme & Test Komutları
```powershell
dotnet build HizliBaglan.sln
dotnet test HizliBaglan.sln
```

## Güvenlik Kuralı
`relay-config.json`, `server.json`, `tech.json`, `client.json`, Cloudflare tünel token'ı veya şifreler asla Git'e eklenmez.
