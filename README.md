# AtoRemoteSupport — Hafif, Hızlı Uzak Bağlantı & Destek Sistemi

> **Proje Hafızası & Cloudflare / 7/24 Relay Devir Rehberi:** Bugüne kadar yapılan tüm geliştirmeler, mimari özet ve Relay sunucusunun Cloudflare/Docker üzerine alınması için [PROJECT_MEMORY.md](PROJECT_MEMORY.md) ve [AGENTS.md](AGENTS.md) dosyalarına bakın. Derleme ve sıkıştırılmış tek-dosya çıktı üretimi için `scripts/publish-release.ps1` kullanılır.

Kendi işlerinizde ve müşterilerinize uzaktan destek verirken kullanabileceğiniz, düşük CPU/RAM tüketimli, **ID/Şifre** ve **İzinsiz Direkt Servis Çağrısı** destekli Windows uzak bağlantı paketi.

## Hazır Çıktılar (`publish/`)

| Klasör | Dosya | Açıklama |
|---|---|---|
| `publish\Teknisyen\` | `AtoRemoteSupport.Panel.exe` | **Sizin kullanacağınız panel.** Dahili Relay sunucusu, Sabit/Hızlı Cloudflare Tüneli, Kayıtlı Bilgisayarlar, Canlı Servis Çağrıları ve Uzak Ekran Görüntüleyici. |
| `publish\Musteri\` | `AtoRemoteSupport.exe` | **Karşı tarafa / kendi diğer PC'nize vereceğiniz uygulama.** Sade müşteri arayüzü: sabit 9 haneli Cihaz ID, şifre ve "Servis Çağrısı Gönder" butonu. |
| `publish\Sunucu\` | `AtoRemoteSupport.Relay.exe` | İsteğe bağlı bağımsız Relay sunucusu (VPS veya Docker üzerinde 7/24 barındırmak isterseniz). |

---

## Sabit Alan Adı ile Kullanım (Cloudflare Zero Trust Tüneli — Ücretsiz)

Arkadaşınızın mevcut Cloudflare hesabındaki **hiçbir web sitesini veya DNS kaydını bozmadan** sadece kullanılmayan yeni bir alt alan adı (ör. `remote.atocam.com`) eklenir:

1. Bilgisayarınıza bir kez `cloudflared` kurun:
   ```powershell
   winget install Cloudflare.cloudflared
   ```
2. Cloudflare Paneli -> **Zero Trust** -> **Networks** -> **Tunnels** -> **Create a tunnel** -> **Cloudflared**.
3. Tünel adı olarak `ato-remote-support` verin ve oluşan **Token** değerini kopyalayın.
4. **Public Hostname** sekmesinde **Add a public hostname**:
   - **Subdomain:** `remote` (veya seçtiğiniz boş bir isim)
   - **Domain:** arkadaşınızın alan adı
   - **Service Type:** `HTTP`
   - **URL:** `127.0.0.1:5150`
5. `AtoRemoteSupport.Panel.exe` içinde üst alana `wss://remote.<alanadiniz>/ws` ve kopyaladığınız Token'ı girip **"Tünel Ayarını Kaydet"** -> **"Cloudflare Tüneli Aç"** butonlarına basın.
6. **"server.json Kaydet"** ile oluşturduğunuz dosyayı `AtoRemoteSupport.exe` yanına koyduğunuzda müşteriler hiç adres görmeden doğrudan bağlanır.

---

## Kullanım Özellikleri

- **ID & Şifre:** Müşteri cihazında **"Sabit şifre kullan"** seçeneği ile kendi bilgisayarlarınıza her zaman aynı şifreyle bağlanabilirsiniz.
- **Servis Çağrısı (İzinsiz Direkt Bağlantı):** Müşteri **"Servis Çağrısı Gönder"** butonuna bastığında çağrı panelinize sesli düşer; listeden seçip **"Direkt Bağlan (İzinsiz)"** dediğinizde onay penceresi olmadan bağlanırsınız.
- **Dosya Kopyala-Yapıştır (`Ctrl+C` / `Ctrl+V`):** İki bilgisayar arasında metin ve dosya kopyala-yapıştır, sürükle-bırak yükleme ve üst çubuktaki **Dosya Yöneticisi** ile büyük dosya aktarımı çalışır.
