# DS Rail Simulator

Bu program, Marmaray hattında (Halkalı ⇄ Gebze, 75,65 km, 43 istasyon) çalışan bir trenin yerine geçer. Trende iki cihaz vardır:

1. **GPS cihazı:** Trenin konumunu bildirir.
2. **Titreşim sensörü:** Tekerleğin raydan aldığı darbeleri ölçer.

Simülatör bu iki cihazın verisini, senin yazacağın sunucuya SignalR üzerinden gönderir. Veri, sahadaki gerçek cihazlardan geldiği gibidir; sahada karşılaşılan koşulları yansıtır.

## Gereksinimler

.NET 11 SDK. Sürüm `global.json` ile sabitlenmiştir. IDE'de `DsRailSim.slnx` dosyasını açabilirsin.

## Çalıştırma

Proje klasöründe:

```bash
dotnet run --project src/DsRailSim
```

Program açılınca iki şey sorar. Önce verileri hangi adrese göndereceğini:

```
İstek atılacak host (ör. http://localhost:5080):
```

Sonra zamanın ne kadar hızlı akacağını:

```
Zaman hızı (1 = gerçek zaman, en fazla 60) [1]:
```

- Host'a `http://` yazmazsan kendisi ekler.
- Hız sorusunda Enter'a basarsan tren gerçek zamanlı gider. Halkalı'dan Gebze'ye bir sefer yaklaşık iki saat sürer.
- Geliştirirken beklememek için hızı artırabilirsin. `10` yazarsan her şey on kat hızlı akar ve bir gidiş-dönüş yaklaşık 27 dakikaya iner.
- Sunucun henüz açık değilse simülatör bağlanana kadar dener; bu sırada veriler cihazda birikir ve bağlantı kurulunca gönderilir.
- Durdurmak için **Ctrl+C**. Kapanırken kaç kayıt gönderdiğini özetler.
- Program her açıldığında yeni bir sefer başlar.

İstersen ikisini komutla da verebilirsin; o zaman program sormaz:

```bash
dotnet run --project src/DsRailSim -- http://localhost:5080 --hiz 10
```

> **Hızlandırırken dikkat:** Hız 1'den büyükse cihazların gönderdiği zaman damgaları da aynı hızla ilerler ve gerçek saatin önüne geçer. Sunucun zamanı kendi saatinden değil, kayıtlardaki zaman damgalarından almalı.

## Ekranda ne görürsün?

Üstte olaylar akar:

```
[09:41:07Z] Yenikapı istasyonundan kalktı → Sirkeci
[09:41:30Z] GPS sinyali kesildi (~95 sn), 23.10 km
[09:43:02Z] [RAIL] hücresel bağlantı koptu (~210 sn), kayıtlar cihazda birikecek
```

En altta tek bir durum satırı sürekli güncellenir:

```
09:44:15Z x1 | GPS ✓ 1834/0 fix | RAIL ✓⇣ 1790/56 | 24.31 km →Gebze 78 km/h Yenikapı → Sirkeci
```

| Parça | Anlamı |
|---|---|
| `✓` / `✗` | Sunucudaki hub'a bağlı mı, değil mi |
| `⇣` | Cihazın hücresel bağlantısı kopuk, kayıtlar cihazda birikiyor |
| `1834/0` | Gönderilen kayıt / cihazda bekleyen kayıt |
| `fix`, `tünel`, `sinyal yok` | GPS'in o anki durumu |
| `24.31 km →Gebze` | Trenin Halkalı'dan uzaklığı ve gittiği yön |

## Sunucuya ne gönderiliyor?

Simülatör sunucundaki iki SignalR hub'ına bağlanır ve her kayıt için hub'daki `ingest` metodunu çağırır. Her çağrıda tek bir kayıt gider.

| Cihaz | Adres | Ne sıklıkla |
|---|---|---|
| GPS | `<host>/gps-telemetry` | Saniyede bir (sinyal varsa) |
| Titreşim sensörü | `<host>/feature-telemetry` | Tren hareket halindeyken saniyede bir, dururken 10 saniyede bir |

- Hub'a bağlanırken adresin sonuna `?routerId=<cihaz kimliği>` eklenir.
- Hub'daki C# metodunun adı `Ingest` olabilir; SignalR metot adlarında büyük/küçük harf ayırmaz.
- Metot hatasız biterse cihaz kaydı teslim edilmiş sayar. Bağlantı hatası ya da zaman aşımında kaydı daha sonra yeniden gönderir.
- Metot hata fırlatırsa cihaz kaydın reddedildiğini kabul eder ve yeniden göndermez.
- Sunucu, istersen `server_message` olayıyla cihaza metin mesajı gönderebilir. Bu zorunlu değildir.

### 1. GPS kaydı

```json
{
  "routerId": "MR-GPS-512",
  "msgId": 1834,
  "payload": {
    "ts": "2026-11-17T09:41:07Z",
    "lat": 41.0034871,
    "lon": 28.9771205,
    "route": "Marmaray: Halkalı - Gebze"
  }
}
```

| Alan | Anlamı |
|---|---|
| `routerId` | GPS cihazının kimliği. |
| `msgId` | Cihazın her kayda verdiği benzersiz sıra numarası (1, 2, 3, …). |
| `payload.ts` | Konumun ölçüldüğü an, UTC. GPS saatidir, doğru kabul edilir. |
| `payload.lat` / `payload.lon` | Enlem ve boylam. Tipik doğruluk yaklaşık 5 m. |
| `payload.route` | Trenin yönü: `Marmaray: Halkalı - Gebze` ya da `Marmaray: Gebze - Halkalı`. |

### 2. Titreşim (RAIL) kaydı

```json
{
  "routerId": "MR-RTR-207",
  "unitId": "2f6c0b8e-…",
  "msgId": 912,
  "payload": {
    "uuid": "2f6c0b8e-…",
    "mid": 912,
    "can_id": 3,
    "ts": "2026-11-17T09:41:05.412Z",
    "source_row_id": 912,
    "record_type": "rail",
    "rail_record": {
      "session_id": 4127,
      "sequence": 38,
      "first_sample_index": 18734000,
      "rms_x": 0.05121, "rms_y": 0.06873, "rms_z": 0.08544,
      "max_micro_rms_x": 0.0712, "max_micro_rms_y": 0.0951, "max_micro_rms_z": 0.1188,
      "peak_raw_x": 611, "peak_raw_y": 702, "peak_raw_z": 1033,
      "peak_offset_x": 417, "peak_offset_y": 88, "peak_offset_z": 731,
      "sample_count": 1000,
      "flags": 0
    }
  }
}
```

Sensör saniyede 1000 kez ölçüm alır ve her saniyeyi tek bir kayıtta özetler: o saniyedeki ortalama titreşim, en sert darbenin büyüklüğü ve saniyenin hangi anında geldiği. Ölçüm üç eksende yapılır:

- **x:** trenin gittiği yön
- **y:** yana doğru
- **z:** yukarı-aşağı. Raydaki kusurlar en çok bu eksende görünür.

**Kayıt kimliği alanları**

| Alan | Anlamı |
|---|---|
| `routerId` | Sensörün bağlı olduğu cihazın kimliği. |
| `unitId`, `payload.uuid` | Sensörün kimliği; ikisi aynı değerdir. |
| `msgId`, `payload.mid`, `payload.source_row_id` | Kaydın benzersiz sıra numarası; üçü aynı değerdir. |
| `payload.can_id` | Sensörün trendeki iç ağ adresi. |
| `payload.ts` | Bu bir saniyelik pencerenin başladığı an, sensörün kendi saatiyle. |
| `payload.record_type` | Kayıt türü; her zaman `rail`. |

**`rail_record` içindeki ölçüm alanları**

| Alan | Anlamı |
|---|---|
| `session_id` | Tren her istasyondan kalktığında yeni bir oturum başlar ve bu sayı bir artar. |
| `sequence` | Kaydın o oturum içindeki sırası (0, 1, 2, …). |
| `first_sample_index` | Sensör açıldığından beri aldığı ölçümlerin sayacı; bu pencerenin ilk ölçümünün numarası. |
| `sample_count` | Penceredeki ölçüm sayısı; her zaman `1000`, yani 1 saniye. |
| `rms_x` / `rms_y` / `rms_z` | O saniyedeki ortalama titreşim, g cinsinden. Hız arttıkça yükselir. |
| `max_micro_rms_x` / `_y` / `_z` | Saniyenin en hareketli küçük diliminin titreşimi, g cinsinden. Ortalamada kaybolan kısa ve sert darbeler burada görünür. |
| `peak_raw_x` / `_y` / `_z` | O saniyedeki en sert darbe, sensörün ham sayısı olarak. 2048 sayım = 1 g. |
| `peak_offset_x` / `_y` / `_z` | En sert darbenin saniyenin kaçıncı milisaniyesinde geldiği (0–999). |
| `flags` | Durum bitleri. Bit 0 = 1 ise darbe ölçülebilecek en yüksek değeri aşmış, 32767'de kırpılmıştır. |

### Sensör hakkında bilinmesi gerekenler

- **Darbenin anı:** `ts + peak_offset / 1000` saniye (her eksen kendi `peak_offset` değeriyle).
- **Sensörün saati:** GPS saatiyle senkron değildir.
- **Sensörün yeri:** Sensör, GPS anteninden hat boyunca **47,5 m Halkalı tarafındadır**. Tren dönmez, ters yöne gider; bu yüzden bu fark iki yönde de Halkalı tarafına doğrudur.

## Hat verisi

`data/marmaray.json` gerçek Marmaray Halkalı–Gebze güzergâhını içerir:

| Alan | Anlamı |
|---|---|
| `track` | Halkalı'dan Gebze'ye sıralı `[enlem, boylam]` noktaları |
| `stations` | 43 istasyon; her birinin adı, koordinatı ve Halkalı'dan uzaklığı (`chainageM`, metre) |
| `tunnels` | Tünel kesimleri; Halkalı'dan uzaklık olarak başlangıç ve bitiş (`fromM`, `toM`, metre) |