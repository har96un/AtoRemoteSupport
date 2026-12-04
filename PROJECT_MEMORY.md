# AtoRemoteSupport (`HizliBaglan`) — Proje Hafızası & Devir Rehberi

> **Bu dosya ne için?** Projede bugüne kadar yapılan tüm teknik geliştirme aşamalarını, mimari haritayı ve özellikle **7/24 bağımsız Relay + Cloudflare tarafını devralacak geliştirici için** gereken tüm teknik sözleşmeyi içerir.  
> **Güvenlik:** Bu dosyada ve depoda hiçbir şifre, API anahtarı, token veya gizli yapılandırma yer almaz.

---

## 1. Proje Özeti
- **Depo:** https://github.com/har96un/AtoRemoteSupport (`HizliBaglan.sln`)
- **Sürüm:** `v1.1.0` (`.NET 8`, C# WinForms, `win-x64` sıkıştırılmış self-contained single-file)
- **Test Durumu:** `dotnet test HizliBaglan.sln` → **40 / 40 geçti**
- **Yayın Çıktıları (`scripts/publish-release.ps1`):**
  - Müşteri (`AtoRemoteSupport.exe`): **~68.88 MB** (QuickSupport + yerleşik kurulum)
  - Teknisyen Paneli (`AtoRemoteSupport.Panel.exe`): **~68.48 MB**
  - Bağımsız Relay Sunucusu (`AtoRemoteSupport.Relay.exe`): **~33.58 MB**

---

## 2. Kronolojik Geliştirme Özeti (Yapılanlar)

### Aşama 1 — Çekirdek Uzak Bağlantı Sistemi (`v1.0.0`)
- Uçtan uca binary WebSocket relay mimarisi (`[1B PacketType][4B PayloadLength LE][Payload]`).
- 9 haneli sabit cihaz ID, dinamik/sabit şifre, PBKDF2-SHA256 + HMAC-SHA256 challenge-response kimlik doğrulama.
- **Müşteri Servis Çağrısı:** Müşteri "Servis Çağrısı Gönder" dediğinde teknisyen onay penceresi olmadan direkt bağlanabilir.
- **DXGI + GDI Hibrit Yakalama:** `Vortice.DXGI`/`Direct3D11` öncelikli, gerekirse otomatik `GDI-DIB` geçişi; tile-tabanlı fark algılama ve Solid/JPEG/Deflate sıkıştırma (`Balanced`, `HighClarity`, `LowBandwidth`), çoklu monitör.
- Çift yönlü metin/dosya pano senkronizasyonu (`Ctrl+C` / `Ctrl+V`), sürükle–bırak yükleme, Dosya Yöneticisi, klavye/fare iletimi (`Alt+Tab`, Görev Yöneticisi, takılı tuş sıfırlama).
- Dahili Relay + Sabit/Hızlı Cloudflare Zero Trust tünel runner (`cloudflared`) ve `server.json` dışa aktarma.

### Aşama 2 — Sohbet, MSN Titretme, TeamViewer Fare & Otomatik Güncelleme (`v1.1.0`)
- **Çift Yönlü Sohbet (`ChatForm`):** Her iki tarafta koyu temalı bağımsız açılır pencere, `[HH:mm]` zaman damgası, `Enter` ile gönderme, `Shift+Enter` yeni satır, `Sohbet (N)` okunmamış sayacı. Müşteride mesaj/titretme gelince otomatik öne gelir.
- **MSN Tarzı Ekran Titretme (`⚡ Titret`):** Sadece teknisyenden müşteriye çalışır (UI, `HostAgent` ve `RelayServer` katmanlarında zorunlu). Müşteri sohbet penceresini öne getirir, görev çubuğunu yakıp söndürür (`FlashWindowEx`), pencereyi `±12px` sallayıp yerine oturtur, sentezlenmiş PCM WAV ses çalar ve 5 sn bekleme süresi (cooldown) uygular. *(Ses akışı isteğe bağlı olarak kapsam dışı bırakıldı.)*
- **TeamViewer Tarzı Fare Paylaşımı:**
  - `RemoteViewerForm`: Aynı istemci koordinatını tekrar gönderen WinForms `MouseMove` taşması deduplikasyon ile giderildi; pencere pasifken hareket gönderilmez.
  - `MouseArbitrator`: Müşteri faresini fiziksel (`> 6px`) oynattığında **1500 ms yerel öncelik** kazanır; teknisyen imleci baskın gelmez ve teknisyende turuncu `Müşteri` imleci görünür.
  - Araç çubuğunda **`Sadece İzle`** modu (fare/klavye/kısayolları kapatır; izleme, sohbet, titretme ve dosya aktarımı açık kalır).
- **Otomatik Güncelleme (`UpdateService`):** SemVer kontrolü, SHA-256 doğrulama, `.bak` geri dönüşlü `.cmd` güncelleyici; Relay üzerinde `/update/manifest.json` ve path-traversal korumalı `/update/files/<dosya>` HTTP uç noktaları.

### Aşama 3 — Dosya Aktarımı İyileştirmeleri
- `FileManagerForm` modal olmaktan çıkarılıp bağımsız pencereye çevrildi (aktarım sürerken uzak ekran kontrolü devam eder).
- Çoklu seçimle indirme (`DirectDownloadMultiRequest`), **`Klasör Gönder`**, Dosya Yöneticisi içine doğrudan **sürükle–bırak** yükleme ve yükleme bitince otomatik klasör listesi yenileme eklendi.
- Çakışmalarda veri kaybını önlemek için otomatik yeniden adlandırma (`dosya (1).ext`), batch bazlı **`İptal`** ve canlı hız (`KB/s` / `MB/s`) göstergesi eklendi.
- `DirectDownload` sırasında teknisyen panosunun üzerine yazılması hatası `TransferBatchInfo` / `TransferBatchComplete` paketleriyle düzeltildi.
- Müşteri `%TEMP%\AtoRemoteSupport_HostIn` oturum sonunda hemen, Teknisyen `%TEMP%\AtoRemoteSupport_TechIn` açılışta >24 saat olanlar temizlenir.

### Aşama 4 — AnyDesk Tarzı Hibrit QuickSupport, Windows Service (UAC) & Müşteri Paketleyici
- **Tek-Dosya Sıkıştırma:** `EnableCompressionInSingleFile=true` ile çıktı boyutları yarıya indirildi (**~68.88 MB**).
- **Hibrit QuickSupport + Kurulum (`AtoRemoteSupport.exe`):**
  - Çift tıkla kurulumsuz QuickSupport olarak açılır.
  - Tek tık **`Bu Bilgisayara Kur (Servis + UAC)`**: `C:\Program Files\AtoRemoteSupport\` altına kopyalar, cihaz ID/şifre/sunucu ayarlarını `ProgramData\AtoRemoteSupport\client.json` dosyasına taşır, `AtoRemoteSupportService` (`LocalSystem`) Windows Servisini kurar ve başlatır, kısayolları ve Program Ekle/Kaldır kaydını oluşturur (`--uninstall` ile temiz kaldırma).
  - `WindowsServiceHost` (`WTSGetActiveConsoleSessionId` + `CreateProcessAsUserW`) aktif oturumda `--system-agent` çalıştırır; `DesktopHelper` (`OpenInputDesktop` + `SetThreadDesktop`) UAC / `Winlogon` ekranında yakalama (`GdiScreenCapturer`) ve girdi (`NativeInput`) masaüstünü otomatik değiştirir.
- **Teknisyen Paneli `Müşteri Paketi` (`CustomerPackageDialog`):** `EmbeddedConfigTrailer` kullanarak sunucu ve güncelleme URL'sini tek `AtoRemoteSupport-Musteri.exe` sonuna gömebilir veya `server.json` + `KULLANIM.txt` içeren `.zip` paketi üretebilir.

---

## 3. Cloudflare & 7/24 Relay Devir Rehberi (Arkadaş İçin)

### Mevcut Durum ve Problem
Şu an Teknisyen Paneli varsayılan olarak **Dahili Relay** (`UseEmbeddedRelay = true`) ile çalışmaktadır. Bu yüzden Teknisyen Paneli ve içindeki `cloudflared` tüneli kapalıyken müşteri tarafındaki `AtoRemoteSupport.exe` `wss://remote.atocam.app/ws` adresine bağlanamaz ve `"Yeniden bağlanılıyor..."` durumunda bekler.

**Hedef:** `HizliBaglan.Relay` bileşenini 7/24 ayakta tutarak müşterinin uygulamayı açtığı anda otomatik bağlanmasını ve teknisyen paneli kapalıyken bile **Servis Çağrısı** bırakabilmesini sağlamak; teknisyenin ise istediği bilgisayardan Teknisyen Panelini açıp dışarıdaki Relay'e bağlanması.

### Relay Sunucu Sözleşmesi (`src/HizliBaglan.Relay/Program.cs` & `src/HizliBaglan.Core/Relay/RelayServer.cs`)
- **HTTP & WebSocket Uç Noktaları:**
  - `GET /health` → `200 OK` JSON (`{"status":"ok","service":"AtoRemoteSupport.Relay"}`)
  - `GET /ws` → WebSocket Upgrade (binary frame'ler; mesaj çerçevesi: `[1B PacketType][4B PayloadLength LE][Payload]`)
  - `GET /update/manifest.json` → `UpdatesDirectory/manifest.json` (opsiyonel otomatik güncelleme manifesti)
  - `GET /update/files/<dosya>` → `UpdatesDirectory/<dosya>` (tek segment güvenli indirme)
- **Ortam Değişkenleri / Parametreler:**
  - `PORT` (varsayılan `5150`), `HOST` (varsayılan `0.0.0.0`)
  - `TECH_KEY` (**önemli:** Teknisyen Paneli'ndeki `TechConfig.TechnicianKey` ile aynı olmalıdır; kimlik doğrulama ve servis çağrısı listesi için kullanılır)
  - `UPDATES_DIR` (opsiyonel; varsayılan `./updates`)
- **Protokol Özeti (Workers / Proxy Portu Düşünülürse):**
  - `RelayServer.cs` yalnızca ince bir durumlu (stateful) yönlendiricidir (~350 satır): aktif `hosts` (`DeviceId -> WebSocket`), `technicians` (`TechnicianKey` doğrulamalı), `activeServiceCalls` ve `sessions` (`SessionId -> (Host, Tech)`) tutar.
  - Oturum kapsamlı tüm paketlerde payload'un ilk 4 byte'ı `uint SessionId` (little-endian) bilgisidir (`PacketCodec.TryReadSessionId`).
  - `ScreenNudge (0x51)` yalnızca teknisyenden host'a yönlendirilir.

### 3 Dağıtım Seçeneği
1. **Docker / VPS / PaaS (En Hızlı — Sıfır Kod Değişikliği):**
   - Repo kökünden `src/HizliBaglan.Relay/Dockerfile` derlenip çalıştırılır (`PORT=5150`, `TECH_KEY=<ortak-anahtar>`).
   - Cloudflare DNS'te `remote.atocam.app` proxy açık (WebSockets aktif) olarak VPS/PaaS'e yönlendirilir veya VPS içinde `cloudflared` çalıştırılır → uç nokta `wss://remote.atocam.app/ws`.
2. **Cloudflare Workers + Durable Objects (Sıfır Sunucu Bakımı):**
   - `src/HizliBaglan.Core/Relay/RelayServer.cs` mantığı tek bir **Durable Object** (`AtoRelayHub`) üzerine TypeScript/JS olarak port edilir (`WebSocketPair` + Hibernation API ile).
   - İstemci ve Teknisyen `.exe`'lerinde hiçbir değişiklik gerekmez; sadece aynı binary framing (`[1B Type][4B Len LE][Payload]`) ve `RegisterHost`/`RegisterTechnician`/`ConnectRequest`/`RouteSessionPacket` kuralları korunur. *(Cloudflare Workers Paid plan ~\$5/ay gerekir.)*
3. **7/24 Açık Ofis/Sunucu PC'sinde `AtoRemoteSupport.Relay.exe` + `cloudflared`:**
   - Açık bir Windows makinesinde `AtoRemoteSupport.Relay.exe --port 5150 --key <ortak-anahtar>` ve `cloudflared tunnel run` servis olarak çalıştırılır (`http://127.0.0.1:5150`).

### 7/24 Relay Kurulduktan Sonra İstemci & Teknisyen Ayarları
- **Teknisyen Paneli (`AtoRemoteSupport.Panel.exe`):**
  1. **Dahili Relay Sunucusu** onay kutusunu kapatın.
  2. **Harici Relay URL** alanına `wss://remote.atocam.app/ws` yazıp **Uygula**'ya basın.
  3. `%LOCALAPPDATA%\AtoRemoteSupport\tech.json` içindeki `TechnicianKey` değerinin sunucudaki `TECH_KEY` ile eşleştiğinden emin olun.
- **Müşteri (`AtoRemoteSupport.exe`):**
  - Varsayılan adres zaten `wss://remote.atocam.app/ws` şeklindedir. Farklı bir alan adı kullanılırsa Teknisyen Paneli'ndeki **`Müşteri Paketi`** butonuyla yeni adres içine gömülü tek `.exe` veya `.zip` üretilebilir.

---

## 4. Dosya Haritası
- `src/HizliBaglan.Core/` — Protokol (`Protocol/`), `RelayServer.cs`, `MouseArbitrator.cs`, `TransferPathHelper.cs`, `EmbeddedConfigTrailer.cs`, `UpdateService.cs`, `AuthCrypto.cs`, `TileDiffer.cs`, `SingleInstanceGuard.cs`
- `src/HizliBaglan.Client/` — Müşteri uygulaması (`HostAgent.cs`, `HostFileManager.cs`, `ClientInstaller.cs`, `WindowsServiceHost.cs`, `DesktopHelper.cs`, `SessionSingleInstance.cs`, `ClientMainForm.cs`, `ChatForm.cs`, `UpdateDialog.cs`)
- `src/HizliBaglan.Technician/` — Teknisyen Paneli (`TechnicianClient.cs`, `CloudflareTunnelRunner.cs`, `TechnicianMainForm.cs`, `RemoteViewerForm.cs`, `FileManagerForm.cs`, `ChatForm.cs`, `CustomerPackageDialog.cs`)
- `src/HizliBaglan.Relay/` — Bağımsız 7/24 Relay (`Program.cs`, `Dockerfile`)
- `scripts/publish-release.ps1` — Sıkıştırılmış self-contained `publish/` betiği
- `tests/HizliBaglan.Tests/` — 40 xUnit birim ve uçtan uca test

---

## 5. Kalan Yol Haritası & Güvenlik Kuralı
- **Kalanlar:** Gerçek ağ / Cloudflare 7/24 Relay & canlı UAC saha testi, `ClientConfig.FixedPassword` için DPAPI şifreleme + parola deneme sınırı (rate limit), opsiyonel E2E oturum şifreleme, kod imzalama (`signtool`).
- **Git Güvenlik Kuralı:** `relay-config.json`, `server.json`, `tech.json`, `client.json`, Cloudflare tünel token'ı veya `TECH_KEY` değerleri **asla** Git'e commit edilmez (`.gitignore` korumalıdır).
