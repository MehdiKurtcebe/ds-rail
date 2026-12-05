# DS Rail İzleme Sistemi (Ray İzleme Platformu)

İstanbul **Marmaray B1 (Halkalı ⇄ Gebze — 75,65 km, 43 istasyon, 4 tünel)** hattı üzerinde çalışan bir trenden gelen canlı GPS ve 1000 Hz 3 eksenli ray titreşim telemetrisini SignalR üzerinden toplayan, tüm kayıtları PostgreSQL'e toplu ve idempotent biçimde kalıcılaştıran, GPS kesintileri ile **12,4 km Boğaz tüneli** dahil tren konumunu takip eden, metre mertebesinde sabit ray kusurlarını tespit edip gerçek zamanlı web arayüzünde görselleştiren uçtan uca izleme sistemi.

---

## İçindekiler

1. [Hızlı Başlangıç (Kurulum & Çalıştırma)](#1-hızlı-başlangıç-kurulum--çalıştırma)
2. [Mimari ve Katman Sorumlulukları](#2-mimari-ve-katman-sorumlulukları)
3. [Teknoloji Seçimleri ve Gerekçeleri](#3-teknoloji-seçimleri-ve-gerekçeleri)
4. [Kullanılan Tasarım Desenleri](#4-kullanılan-tasarım-desenleri)
5. [Veri Erişim Kararları, DbContext Yaşam Döngüsü ve Toplu Yazım](#5-veri-erişim-kararları-dbcontext-yaşam-döngüsü-ve-toplu-yazım)
6. [Konumlandırma, Saat Senkronizasyonu ve Kusur Tespiti Algoritmaları](#6-konumlandırma-saat-senkronizasyonu-ve-kusur-tespiti-algoritmaları)
7. [API Sözleşmesi, SignalR Hub'ları ve Bonus Özellikler](#7-api-sözleşmesi-signalr-hubları-ve-bonus-özellikler)
8. [Testler ve Uçtan Uca Doğrulama](#8-testler-ve-uçtan-uca-doğrulama)
9. [Varsayımlar ve Bilinen Sınırlar / Eksik Bırakılan Kısımlar](#9-varsayımlar-ve-bilinen-sınırlar--eksik-bırakılan-kısımlar)

---

## 1. Hızlı Başlangıç (Kurulum & Çalıştırma)

### Gereksinimler
- **Docker** ve **Docker Compose v2** (tüm sistemin tek komutla çalışması için yeterlidir).
- Simülatörü veya birim testlerini host üzerinde çalıştırmak için **.NET 11 SDK** (`11.0.100`, `global.json` ile sabitlenmiştir).

### Tek Komutla Sistemi Başlatma

Ek bir host kurulumu veya manuel veritabanı adımı gerekmez; EF Core migration'ları API başlangıcında otomatik olarak uygulanır:

```bash
docker compose up --build
```

*(İsteğe bağlı olarak `.env.example` dosyasını `.env` olarak kopyalayıp port, veritabanı veya JWT gizli anahtarlarını özelleştirebilirsiniz. `.env` yoksa `docker-compose.yml` güvenli yerel geliştirme varsayılanlarıyla sorunsuz açılır.)*

### Servis Adresleri

| Servis | Adres | Açıklama |
|---|---|---|
| **Web Arayüzü (React + Nginx)** | `http://localhost:3000` | Canlı Marmaray haritası, kusur listesi/detayı, TR/EN, JWT giriş |
| **Backend API & Simülatör Hub'ları** | `http://localhost:5080` | REST API, `/gps-telemetry`, `/feature-telemetry`, `/hubs/monitoring` |
| **OpenAPI 3.2 Şeması** | `http://localhost:5080/openapi/v1.json` | Otomatik üretilen REST API dokümantasyonu |
| **Health Checks** | `http://localhost:5080/health/live`<br>`http://localhost:5080/health/ready` | Süreç canlılığı ve PostgreSQL + `marmaray.json` hazırlık kontrolü |
| **PostgreSQL 17** | `localhost:5432` | Kalıcı telemetri ve ray kusuru veritabanı |

### Simülatörü Bağlama (Orijinal, Değiştirilmemiş Simülatör)

Sistem `healthy` duruma geçtikten sonra yeni bir terminalde orijinal simülatörü başlatın:

```bash
# Gerçek zamanlı (1x)
dotnet run --project ds-rail-simulator/src/DsRailSim -- http://localhost:5080

# Hızlandırılmış geliştirme/test (10x veya 60x)
dotnet run --project ds-rail-simulator/src/DsRailSim -- http://localhost:5080 --hiz 20
```

> **Not:** `ds-rail-simulator/` dizinindeki hiçbir dosya değiştirilmemiştir. Sistem zaman damgası olarak kesinlikle sunucu saatini (`DateTime.UtcNow`) değil, gelen telemetri kayıtlarındaki GPS/sensör zaman damgalarını kullanır; bu nedenle `--hiz 1..60` hızlandırmalarının tamamında tutarlı çalışır.

### Ortam Değişkenleri (`.env.example`)

| Değişken | Varsayılan | Açıklama |
|---|---|---|
| `POSTGRES_DB` / `POSTGRES_USER` / `POSTGRES_PASSWORD` | `dsrail` / `dsrail` / *(dev varsayılanı)* | PostgreSQL erişim bilgileri (`api` bağlantı dizesi Compose içinde bunlardan türetilir) |
| `API_PORT` / `WEB_PORT` / `POSTGRES_PORT` | `5080` / `3000` / `5432` | Host port eşlemeleri |
| `Jwt__Issuer` / `Jwt__Audience` / `Jwt__SigningKey` | `DsRail.Api` / `DsRail.Web` / *(32+ karakter)* | JWT Access Token imzalama parametreleri |
| `Jwt__AccessTokenMinutes` / `Jwt__RefreshTokenDays` | `15` / `7` | Access ve Refresh token geçerlilik süreleri |
| `Auth__ProtectReadEndpoints` | `false` | Otomatik değerlendirme script'lerinin `/api/train`, `/api/defects`, `/api/defects/{id}` uç noktalarına doğrudan erişebilmesi için varsayılan `false`; `true` yapıldığında okuma uçları da JWT gerektirir |
| `Auth__SeedDemoUser__*` | `operator@dsrail.local` / `ChangeMe123!` | İlk açılışta isteğe bağlı demo operatör kullanıcısı oluşturur (boş bırakılırsa seed yapılmaz) |

---

## 2. Mimari ve Katman Sorumlulukları

Sistem, bağımlılık yönünün kesinlikle içe doğru aktığı **Clean Architecture** prensibine göre 4 ana backend projesi, 1 izole domain birim test projesi ve 1 bağımsız React SPA projesinden oluşur. Katman sınırları `tests/DsRail.Domain.Tests/ArchitectureGuardTests.cs` içindeki otomatik refleksiyon testleriyle korunur.

### Katman Bağımlılık Diyagramı

```mermaid
flowchart TB
    Web["web/ (React 19 + TypeScript 7 + Vite 8 + Leaflet + Tailwind 4 + Nginx)"]
    Sim["ds-rail-simulator (Orijinal Simülatör — Değiştirilmez)"]

    subgraph Backend[".NET 11 Clean Architecture Solution (DsRail.slnx)"]
        Api["DsRail.Api<br/>Minimal API Endpoints · SignalR Hubs · RFC 9457 IExceptionHandler<br/>OpenAPI · JWT Bearer · Serilog · Health Checks · Composition Root"]
        Infra["DsRail.Infrastructure<br/>EF Core 11 (Npgsql) · Migrations · Bounded Channel Queue<br/>Batch Writer Worker · LiveTelemetryProcessor · JWT/PBKDF2 Auth"]
        App["DsRail.Application<br/>MediatR CQRS Handlers · Fixed REST DTOs · FluentValidation 12<br/>Narrow Application Ports (I* Interfaces) · ValidationBehavior"]
        Domain["DsRail.Domain<br/>Entities · Value Objects · Marmaray RailLine Geometry<br/>GPS Filter · ClockSyncEstimator · TrainTracker · ImpactDetector<br/>TrajectoryResolver · DefectClusterer · TelemetryProcessingEngine<br/>(ZERO external NuGet dependencies)"]
    end

    PG[("PostgreSQL 17<br/>7 Snake-Case Tables<br/>13 Indexes · 3 FKs")]
    Tests["DsRail.Domain.Tests (xUnit)<br/>29 Pure Unit & Multi-Pass Simulation Tests<br/>(No DB / No Network)"]

    Sim -- "SignalR /gps-telemetry & /feature-telemetry" --> Api
    Web -- "REST /api/* & SignalR /hubs/monitoring (Nginx Proxy)" --> Api
    Api --> App
    Api --> Infra
    Infra --> App
    App --> Domain
    Infra --> PG
    Tests --> Domain
```

### Uçtan Uca Telemetri Akış Diyagramı

```mermaid
sequenceDiagram
    participant Sim as DS Rail Simulator
    participant Hub as SignalR Hubs<br/>(/gps-telemetry & /feature-telemetry)
    participant Ch as TelemetryIngestionQueue<br/>(Bounded Channels, cap=50k)
    participant Writer as TelemetryBatchWriterService<br/>(BackgroundService)
    participant PG as PostgreSQL 17
    participant Proc as LiveTelemetryProcessor<br/>+ TelemetryProcessingEngine
    participant UIHub as MonitoringHub<br/>(/hubs/monitoring)
    participant Web as React Web UI

    Sim->>Hub: Invoke("ingest", payload)
    Hub->>Hub: JSON Parse + FluentValidation<br/>(Hatalı kayıt -> log + HubException)
    Hub->>Ch: TryEnqueue (non-blocking, DB erişimi yok)
    Hub-->>Sim: Hızlı ACK (timeout/backpressure riski yok)

    loop Her 250 ms veya 200 kayıt
        Writer->>Ch: Batch drain + bellek içi (router_id, msg_id) tekilleştirme
        Writer->>PG: Yeni AsyncServiceScope -> NpgsqlBatch Transaction<br/>INSERT ... ON CONFLICT (router_id, msg_id) DO NOTHING RETURNING id
        PG-->>Writer: Yalnızca gerçekten yeni eklenen kayıt ID'leri
        Writer->>Proc: OnGpsBatchPersisted / OnRailBatchPersisted
        Proc->>Proc: _gate altında saf Domain motoru güncellemesi<br/>(GPS filtre, saat senkronu, tünel izleme, kusur kümeleme)
        Proc->>PG: _persistGate altında yeni AsyncServiceScope + ExecutionStrategy<br/>train_state_snapshots, rail_defects, defect_measurements upsert
        Proc->>UIHub: Kısılmış (throttled) canlı yayın:<br/>TrainUpdated / DefectsUpdated / DiagnosticsUpdated
        UIHub-->>Web: Gerçek zamanlı WebSocket push (sıfır REST polling)
    end
```

### Katman Sorumlulukları ve Dizin Yapısı

```text
/
├── docker-compose.yml                # postgres, api, web tek komut orkestrasyonu
├── .env.example                      # Ortam değişkeni şablonu
├── data/marmaray.json                # Marmaray B1 hat, 43 istasyon ve 4 tünel geometrisi
├── ds-rail-simulator/                # Orijinal simülatör (dokunulmaz)
├── src/
│   ├── DsRail.Domain/                # Saf iş mantığı & sinyal işleme algoritmaları (0 NuGet paketi)
│   ├── DsRail.Application/           # CQRS sorgu/komutları, sabit API DTO'ları, FluentValidation, dar portlar
│   ├── DsRail.Infrastructure/        # EF Core DbContext, migration'lar, NpgsqlBatch yazıcı, canlı motor koordinatörü, JWT
│   └── DsRail.Api/                   # Thin sunum katmanı: Minimal API uçları, SignalR hub'ları, ProblemDetails, Serilog, OpenAPI
├── tests/
│   └── DsRail.Domain.Tests/          # Saf xUnit testleri (geometri, saat senkronu, tünel, kusur tespiti, mimari koruma)
└── web/                              # React 19 + TypeScript 7 + Vite 8 + Leaflet + Tailwind 4 + i18next (TR/EN) + Nginx
```

- **`DsRail.Domain`:** Hiçbir framework, ORM, HTTP veya SignalR bağımlılığı içermez. Tüm fiziksel hesaplamalar (`RailLine`, `GpsFixProcessor`, `ClockSyncEstimator`, `TrainTracker`, `ImpactDetector`, `TrajectoryResolver`, `DefectClusterer`, `TelemetryProcessingEngine`) veritabanı ve ağ olmadan milisaniyeler içinde test edilebilir.
- **`DsRail.Application`:** Yalnızca `DsRail.Domain`, `MediatR` ve `FluentValidation` paketlerine bağımlıdır. İş akışlarını, doğrulama kurallarını, dışa dönük değişmez sözleşme DTO'larını ve altyapıdan beklediği dar arayüzleri (`IMonitoringReadStore`, `IIngestionQueue`, `ILiveMonitoringState`, `IMonitoringNotifier`, `IUserAuthStore`, `ITokenService`, `IPasswordHasher`, `IRailLineProvider`) tanımlar.
- **`DsRail.Infrastructure`:** `Application` portlarını PostgreSQL/EF Core 11, `System.Threading.Channels`, `BackgroundService` ve JWT/PBKDF2 servisleriyle gerçekleştirir.
- **`DsRail.Api`:** İş kuralı barındırmayan ince giriş/çıkış katmanıdır. REST Minimal API uçlarını, 3 SignalR hub'ını, `GlobalExceptionHandler` (RFC 9457), Serilog istek loglamasını, `/health/*` kontrollerini ve OpenAPI şemasını bağlar.

---

## 3. Teknoloji Seçimleri ve Gerekçeleri

| Katman | Seçilen Teknoloji & Sürüm | Neden Seçildi? |
|---|---|---|
| **Runtime & Web Framework** | **.NET 11 (`net11.0`)**, ASP.NET Core Minimal APIs | Simülatörle aynı modern LTS/güncel .NET 11 ekosistemi; Minimal API'ler düşük bellek ayak izi, yüksek throughput ve yerleşik OpenAPI (`Microsoft.AspNetCore.OpenApi 11.0.0`) entegrasyonu sağlar. |
| **Gerçek Zamanlı İletişim** | **ASP.NET Core SignalR** & **`@microsoft/signalr 11.0.0`** | Simülatörün DsXr v2 SignalR sözleşmesiyle doğrudan uyumludur; aynı altyapı `/hubs/monitoring` üzerinden web arayüzüne REST polling olmadan gerçek zamanlı push akışı sağlar. |
| **Veritabanı & ORM** | **PostgreSQL 17 (`postgres:17-alpine`)** + **EF Core 11 (`Npgsql.EntityFrameworkCore.PostgreSQL 11.0.0`)** | Zaman serisi telemetri kayıtları için güçlü indeksleme (B-Tree, bileşik, kısmi `WHERE` indeksleri), yerleşik `timestamptz` desteği, `INSERT ... ON CONFLICT DO NOTHING RETURNING id` atomik idempotency ve güvenli EF Core migration yönetimi sunar. |
| **CQRS & Mediator** | **MediatR `12.5.0`** | HTTP uçlarını ince tutup okuma/yazma akışlarını handler'lara ayırır ve `ValidationBehavior` ile çapraz doğrulama hattı sunar. *(Lisans Notu: `12.5.0`, MediatR'ın son açık kaynak `Apache-2.0` sürümü olduğu için kasıtlı olarak sabitlenmiştir; `13.0.0–15.0.0` ticari / RPL-1.5 lisans anahtarı gerektirir.)* |
| **Doğrulama (Validation)** | **FluentValidation `12.2.0`** | Hem CQRS isteklerini (`ValidationBehavior`) hem de SignalR telemetri zarflarını bildirimci, okunabilir ve test edilebilir kurallarla doğrular; hatalar otomatik olarak RFC 9457 `ValidationProblemDetails` yanıtına dönüşür. |
| **Gözlemlenebilirlik** | **Serilog `11.0.0`** + **ASP.NET Core Health Checks** | Yapılandırılmış (structured) log çıktısı, `/health` gürültüsünü bastıran özelleştirilmiş istek loglama seviyeleri ve Docker/orkestrasyon için `/health/live` & `/health/ready` uçları sağlar. |
| **Kimlik Doğrulama** | **JWT Bearer `11.0.0`** + **PBKDF2-HMAC-SHA256 (`210k` iterasyon)** | Kısa ömürlü JWT Access Token (15 dk) + veritabanında SHA-256 hash'li saklanan Refresh Token rotasyonu ve yeniden kullanım (reuse) tespiti ile modern güvenli oturum yönetimi sağlar. |
| **Frontend & Harita** | **React `19.3`**, **TypeScript `7.0`**, **Vite `8.4` (Rolldown)**, **Leaflet `1.9.4` (`react-leaflet 5`)**, **Tailwind CSS `4.3`**, **`i18next 27` (`react-i18next 18`)**, **Lucide `1.84`** | Hızlı derleme (`< 1 sn`, Rolldown `codeSplitting`), sıfır API anahtarı gerektiren OpenStreetMap harita katmanı, katı tip güvenliği (`strict: true`), 60x hızlandırmada bile akıcı DOM güncellemesi ve tam TR/EN dil desteği. |
| **Test** | **xUnit `2.9.3`**, **`Microsoft.NET.Test.Sdk 18.12`**, **`xunit.runner.visualstudio 4.0`** | Veritabanı veya ağ gerektirmeyen 29 hızlı birim + çok geçişli Marmaray simülasyon testi ve Clean Architecture bağımlılık koruma testi. |
| **Konteynerizasyon** | **Docker Multi-Stage** (`dotnet/sdk:11.0` → `aspnet:11.0`, `node:26-alpine` → `nginx:stable-alpine`) | Küçük çalışma zamanı imajları, non-root API kullanıcısı (`$APP_UID`), WebSocket başlıklarını destekleyen Nginx ters vekili ile sıfır CORS sürtünmesi ve tek komut `docker compose up`. |

---

## 4. Kullanılan Tasarım Desenleri

| Tasarım Deseni | Nerede Kullanıldı? | Hangi Somut Problemi Çözer? |
|---|---|---|
| **Clean Architecture & Dependency Inversion (Dar Portlar)** | `DsRail.Application/Abstractions/ApplicationPorts.cs` | İş kurallarını (`DsRail.Domain`) EF Core, SignalR ve HTTP'den tamamen izole eder. Gereksiz soyutlama yaratacak jenerik `IRepository<T>` sarmalayıcıları **özellikle kullanılmamış**, bunun yerine her biri net sorumluluğa sahip dar portlar (`IMonitoringReadStore`, `IIngestionQueue`, `ILiveMonitoringState`, `IMonitoringNotifier`, `IUserAuthStore`) tanımlanmıştır. |
| **CQRS + Mediator + Pipeline Behavior** | `DsRail.Application/Features/*`, `ValidationBehavior<,>` | Okuma sorgularıyla (`GetTrainState`, `GetDefects`, `GetDefectDetail`, `GetRailLine`, `GetSystemDiagnostics`) yazma komutlarını (`Register`, `Login`, `Refresh`, `Logout`) ayrıştırır; tüm istekler merkezi `ValidationBehavior` üzerinden geçerek tekrarlı doğrulama kodunu ortadan kaldırır. |
| **Producer–Consumer (Bounded Channel)** | `TelemetryIngestionQueue` + `TelemetryBatchWriterService` | SignalR `ingest` çağrılarını PostgreSQL disk I/O'sundan tamamen ayırır. `--hiz 60` altındaki ani backlog boşalmalarında bile hub anında yanıt döner, bellek `50.000` kayıtla sınırlandırılır ve veritabanı yükü toplu yazımlarla dengelenir. |
| **Dual-Gate Concurrency Isolation** | `LiveTelemetryProcessor` (`_gate` & `_persistGate`) | Hızlı bellek içi domain motoru (`_gate`) ile PostgreSQL türetilmiş durum yazımını (`_persistGate`) ayrı kilitlerle serileştirir. Böylece paralel çalışan GPS ve RAIL batch döngüleri `defect_measurements` üzerinde eşzamanlı yazım yarışına (`23505`) girmez ve eski bir batch daha güncel küme durumunun üzerine yazamaz. |
| **Centralized Exception Handling (RFC 9457)** | `GlobalExceptionHandler` (`IExceptionHandler`) | `ValidationException` → `400`, `NotFoundException` → `404`, `ConflictException` → `409`, `UnauthorizedAccessException` → `401`, beklenmeyen hatalar → `500` olarak standart RFC 9457 `ProblemDetails` + `traceId` formatına dönüştürülür (Production'da stack trace gizlenir). |
| **Observer / Real-Time Server Push** | `IMonitoringNotifier` → `SignalRMonitoringNotifier` → `MonitoringHub` | Domain/processing katmanını SignalR'a doğrudan bağlamadan, yalnızca anlamlı durum değişikliklerinde (tren güncellemeleri max ~5 Hz, teşhisler ~1 Hz, kusurlar değiştiğinde anında) web istemcilerine push gönderir; frontend'de sıfır polling sağlar. |

---

## 5. Veri Erişim Kararları, DbContext Yaşam Döngüsü ve Toplu Yazım

### `DbContext` Yaşam Döngüsü Yönetimi (Bağlama Göre)

EF Core `DbContext` iş parçacığı güvenli (thread-safe) değildir ve kısa ömürlü bir Unit of Work olarak tasarlanmıştır. Bu projede `AppDbContext` **hiçbir zaman** bir Singleton içinde tutulmaz ve eşzamanlı görevler arasında paylaşılmaz:

| Çalışma Bağlamı | Yaşam Süresi | `AppDbContext` Nasıl Elde Edilir? | Gerekçe |
|---|---|---|---|
| **HTTP İstekleri** (`MonitoringEndpoints`, `AuthEndpoints`) | **Scoped** (her HTTP isteği için tek örnek) | Standart ASP.NET Core DI container üzerinden `IMonitoringReadStore` ve `IUserAuthStore` servislerine Scoped olarak enjekte edilir. | İstek bitiminde otomatik dispose edilir. Tüm salt-okunur sorgular (`MonitoringReadStore`) change-tracker maliyetini sıfırlamak için `.AsNoTracking()` ve doğrudan DTO projeksiyonu kullanır. |
| **SignalR Telemetri Hub'ları** (`/gps-telemetry`, `/feature-telemetry`) | **Transient** (her hub çağrısı) | **Hub içinde `DbContext` kesinlikle kullanılmaz.** Hub yalnızca JSON parse + FluentValidation yapıp kaydı non-blocking biçimde Singleton `IIngestionQueue` (`Channel<T>`) kuyruğuna ekler. | Simülatörün 10 sn SignalR zaman aşımına takılmayı önler; saniyede 60+ kayıtlık hızlandırılmış akışta her mesaj için ayrı DB gidiş-dönüşü yapılmasını engeller. |
| **Arka Plan Servisleri & Singleton Koordinatörler** (`TelemetryBatchWriterService`, `LiveTelemetryProcessor`, `DatabaseInitializerService`) | **Singleton** (uygulama ömrü) | Her toplu yazım (batch), türetilmiş küme senkronizasyonu veya başlangıç migration/replay adımı için **`IServiceScopeFactory.CreateAsyncScope()`** ile taze bir DI scope açılır, `AppDbContext` bu kapsamdan alınır ve işlem biter bitmez `await using` ile hemen dispose edilir. | Singleton içine Scoped `DbContext` sızmasını (captive dependency), bellek büyümesini (change tracker şişmesi) ve eşzamanlı kullanım hatalarını kesin olarak önler. |

### Toplu Yazım (Batch Write) ve Katı İdempotency Stratejisi

Simülatör saha koşullarını yansıtmak üzere kayıtların yaklaşık `%1,5`'ini yinelenen (duplicate) biçimde yeniden gönderir ve hücresel kopmalar sonrası birikmiş kayıtları (backlog) karışık sırayla aktarır. Standart EF Core `AddRange` + `SaveChangesAsync` bu senaryoda tek bir duplicate yüzünden tüm batch'i `23505 unique_violation` ile iptal eder.

Bunu önlemek için `TelemetryBatchWriterService` iki aşamalı bir strateji uygular:
1. **Tamponlama & Bellek İçi Tekilleştirme:** GPS ve RAIL kanallarını ayrı döngülerle okur; en fazla **`200` kayıt** biriktiğinde veya **`250 ms`** dolduğunda batch'i boşaltır ve aynı batch içindeki mükerrer `(router_id, msg_id)` çiftlerini bellek içinde eler.
2. **Tek Transaction'da `NpgsqlBatch` + `ON CONFLICT DO NOTHING RETURNING id`:** Kısa ömürlü scope içindeki PostgreSQL bağlantısı üzerinden tek bir transaction'da parametreli `NpgsqlBatch` çalıştırılır:
   ```sql
   INSERT INTO rail_telemetry_records (...) VALUES ($1, ..., $26)
   ON CONFLICT (router_id, msg_id) DO NOTHING
   RETURNING id;
   ```
   - Yinelenen kayıtlar veritabanı seviyesinde `ux_gps_telemetry_router_msg` / `ux_rail_telemetry_router_msg` tekil indeksleri sayesinde hatasız atlanır.
   - `RETURNING id` yalnızca gerçekten yeni eklenen satırların kimliklerini döndürür; böylece `LiveTelemetryProcessor` hiçbir duplicate kaydı ikinci kez işlemez veya `passCount`'u şişirmez.

### Türetilmiş Durum Transaction'ları ve Yeniden Başlatma Geri Yüklemesi

- `LiveTelemetryProcessor.PersistDerivedStateAsync`, EF Core `EnableRetryOnFailure` ile uyumlu biçimde `db.Database.CreateExecutionStrategy().ExecuteAsync(...)` içinde atomik bir veritabanı transaction'ı açar.
- Geriye dönük yeniden konumlandırma (relocalization) sırasında iki aday küme birleştiğinde, `ON DELETE CASCADE` yabancı anahtar kuralının yeniden atanan ölçümleri yanlışlıkla silmemesi için önce aktif kümeler ve yeniden bağlanan `defect_measurements` kayıtları `SaveChangesAsync` ile yazılır, ardından artık kullanılmayan eski kümeler silinir.
- API konteyneri yeniden başlatıldığında `DatabaseInitializerService`, önce bekleyen EF Core migration'larını (retry ile) uygular, ardından PostgreSQL'deki `gps_telemetry_records` ve `rail_telemetry_records` tablolarını **zaman damgasına göre kronolojik harmanlayarak (merge-interleave)** motoru geri yükler (`BootstrapFromDatabaseAsync`). Böylece saat senkronizasyonu ve doğrulanmış tüm kusurlar restart sonrasında eksiksiz korunur.

### Veritabanı Şeması, Kısıtlamalar ve İndeksler

Tüm tablolar `snake_case` isimlendirme ve `timestamp with time zone` (UTC) kullanır (`InitialCreate` migration'ı):

| Tablo | Amaç | Kısıtlamalar & İndeksler |
|---|---|---|
| `gps_telemetry_records` | Ham GPS fix kayıtları + iz düşüm mesafesi | `UNIQUE (router_id, msg_id)` (`ux_gps_telemetry_router_msg`), `INDEX (recorded_at_utc)` |
| `rail_telemetry_records` | Ham 1 Hz titreşim özet kayıtları | `UNIQUE (router_id, msg_id)` (`ux_rail_telemetry_router_msg`), `INDEX (sensor_ts_utc)`, `INDEX (session_id, sequence)`, **kısmi indeks** `INDEX (is_impact_candidate, is_processed) WHERE is_impact_candidate = true` |
| `rail_defects` | Tespit edilen ve aday ray kusuru kümeleri | `INDEX (chainage_m)`, `INDEX (is_confirmed, confidence)` |
| `defect_measurements` | Bir kusura katkı sağlayan darbe ölçümleri | `FK defect_id → rail_defects(id) ON DELETE CASCADE`, `FK rail_record_id → rail_telemetry_records(id) ON DELETE CASCADE`, `UNIQUE (rail_record_id)` (`ux_defect_measurements_rail_record_id`), `INDEX (defect_id, impact_time_utc)`, `INDEX (estimated_chainage_m)` |
| `train_state_snapshots` | Son bilinen tren durumu ve saat senkron özeti | Tek satır anahtarı (`id = 'active'`), restart sonrası anında `/api/train` tutarlılığı |
| `users` | Kayıtlı operatör hesapları | `UNIQUE (email)` (`ux_users_email`) |
| `refresh_tokens` | SHA-256 hash'li refresh token aileleri | `FK user_id → users(id) ON DELETE CASCADE`, `UNIQUE (token_hash)`, `INDEX (user_id, revoked_at_utc)` |

---

## 6. Konumlandırma, Saat Senkronizasyonu ve Kusur Tespiti Algoritmaları

Tüm algoritmalar `DsRail.Domain` içinde tamamen fiziksel ve istatistiksel ilkelere göre geliştirilmiştir (hiçbir sabit simülatör tohumu veya yapay kısayol yoktur):

1. **Hat Geometrisi & Harita Eşleme (`RailLine`):**
   - `data/marmaray.json` poligonu boyunca kümülatif Haversine uzunluğu (`75.650,6 m`), 43 istasyon ve 4 tünel kesimi yüklenir.
   - Her GPS noktası yerel ENU düzleminde en yakın hat segmentine dikey olarak yansıtılır (`Project`); hat mesafesi (`chainageM`) → `(lat, lon)` dönüşümü (`PositionAt`) tam parça doğrusal interpolasyonla yapılır.
2. **GPS Aykırı Değer Filtreleme & İzleme (`GpsFixProcessor`):**
   - Hattan `> 22 m` sapan veya fiziksel hız sınırını (`> 34 m/s`) aşan tekil GPS sıçramaları reddedilir; gerçek pozisyon geçişlerinde 3 ardışık tutarlı fix ile otomatik konsensüs toparlanması sağlanır.
   - 1B Kalman filtresi konum gürültüsünü (~5 m) yumuşatır; karışık sırayla gelen backlog kayıtları zaman çizelgesine geriye dönük yerleştirilir.
   - GPS hız serisi, sıfır faz gecikmeli 6 noktalı simetrik **Savitzky-Golay türevi** ile hesaplanır.
3. **Otomatik Saat Sapması & Kayma Kestirimi (`ClockSyncEstimator` — Bonus + Kritik Doğruluk):**
   - Dikey Z darbelerinden etkilenmeyen yatay titreşim büyüklüğü (`0.5 * (rms_x + rms_y)`) hızın güçlü bir göstergesidir.
   - 5 noktalı binom yumuşatma (`[1,4,6,4,1]/16`), durak boşluklarında sıfır dereceli tutma (ZOH) ve **Hann pencereli çapraz kovaryans** ile `(-10 sn, +10 sn)` aralığında kaba→ince parabolik iç-tepe gecikme araması yapılır (sınır rampaları reddedilir).
   - Çoklu pencere çapalarından **Theil-Sen medyan eğim regresyonu** ile saat kayması (`driftPpm`) kestirilir; eşzamanlı olarak çevrimiçi **RMS → hız kalibrasyon modeli** öğrenilir.
   - Her iki yönde GPS altında gözlenen doğrulanmış kusurlar varsa Stage C iki yönlü kalıntı düzeltmesi (`Δt = (s_Gebze - s_Halkalı) / (v_Gebze + v_Halkalı)`) ile saat doğruluğu milisaniye seviyesine indirilir.
4. **Tünel ve GPS Kesintisinde Konum Tahmini (`TrainTracker` & `TrajectoryResolver`):**
   - Marmaray'ın **12,4 km Boğaz tüneli** (`19.865,1 m – 32.262,9 m`) içinde 3 yeraltı istasyonu (**Yenikapı, Sirkeci, Üsküdar**) bulunur.
   - `rail_record.session_id` her istasyon kalkışında `1` artar (kırmızı sinyal beklemelerinde artmaz). Bu fiziksel özellik sayesinde GPS kesintisi boyunca kalibreli RMS hız integrasyonu her yeraltı istasyon kalkışında kesin istasyon metresine yeniden çapalanır; gerçekçi `uncertaintyM` dinamik olarak hesaplanır.
   - GPS sinyali geri geldiğinde (veya istasyon çapaları netleştiğinde), tünel içinde kaydedilen darbeler çapa-çapa **normalize edilmiş RMS hız integrasyonu** ile geriye dönük olarak yeniden konumlandırılır.
   - Her darbe anı (`ts + peak_offset_z / 1000`) saat modeliyle GPS saatine çevrilir ve fiziksel anten–sensör mesafesi her iki yönde de Halkalı tarafına doğru uygulanır: **`s_sensör = s_anten - 47,5 m`**.
5. **Darbe Tespiti, Kümeleme ve Güven Skoru (`ImpactDetector` & `DefectClusterer`):**
   - Hızla artan normal yuvarlanma titreşiminden bağımsızlaşmak için `max_micro_rms_z / baseline_rms_z` oranı, hız-normalize fazla pik sayımı, eksenler arası milisaniye çakışması (`peak_offset` uyumu) ve ADC kırpılma bayrağı (`flags & 1`) birlikte puanlanır.
   - Konumlandırılan darbeler belirsizliğe uyarlanan uzamsal yarıçapla kümelenir; aynı geçişte ardışık saniyelere düşen çoklu darbeler tek geçiş (`passKey`) olarak sayılır.
   - Tek seferlik sahte darbeler (balast/yabancı cisim) aday kümede kalır; yalnızca **en az 2 farklı geçişte (`passCount >= 2`)** tekrarlanan fiziksel kusurlar doğrulanır (`GET /api/defects`).
   - Her kusurun konumu yön-dengeli ters-varyans ağırlıklı merkez olarak hesaplanır, `id` UUID'si geriye dönük güncellemelerde sabit tutulur ve geçiş sayısı, yön çeşitliliği, konum saçılımı ile darbe şiddetine göre kalibreli `confidence` (`0..1`) üretilir.

---

## 7. API Sözleşmesi, SignalR Hub'ları ve Bonus Özellikler

### Sabit Değerlendirme REST Uç Noktaları (Sözleşme Birebir Korunur)

| Metot & Yol | Açıklama | Temel Alanlar |
|---|---|---|
| `GET /api/train` | Anlık tren durumu (henüz telemetri yoksa `404 ProblemDetails`) | `timestampUtc`, `chainageM`, `lat`, `lon`, `speedKmh`, `direction` (`"Gebze"` \| `"Halkalı"`), `source` (`"gps"` \| `"estimate"`), `uncertaintyM` |
| `GET /api/defects` | Doğrulanmış ray kusurları listesi (`?minConfidence=` opsiyonel) | `id`, `chainageM`, `lat`, `lon`, `confidence`, `passCount`, `firstSeenUtc`, `lastSeenUtc` |
| `GET /api/defects/{id}` | Tek bir kusurun özeti ve katkı sağlayan tüm titreşim ölçümleri | Özet alanları + `measurements[]` (`impactTimeUtc`, `estimatedChainageM`, `positionUncertaintyM`, `positionSource`, `direction`, `speedKmh`, `sessionId`, `passKey`, `peakRawZ`, `maxMicroRmsZ`, `rmsZ`, `impactScore`, `isSaturated`) |

### Yardımcı, Gözlemlenebilirlik ve Kimlik Doğrulama Uç Noktaları

| Metot & Yol | Yetki | Açıklama |
|---|---|---|
| `GET /api/line` | Varsayılan açık | Marmaray B1 hat poligonu, 43 istasyon ve 4 tünel verisi |
| `GET /api/diagnostics` | Varsayılan açık | Canlı saat sapması (`clockOffsetSeconds`), kayma (`clockDriftPpm`), güven, kuyruk derinliği ve işlenen kayıt sayaçları |
| `POST /api/auth/register` / `login` / `refresh` / `logout` | Açık | Kullanıcı kaydı, JWT Access + Refresh token üretimi, token rotasyonu ve iptali |
| `GET /api/auth/me` | `[Authorize]` | Oturum açmış operatör profili |
| `GET /health`, `/health/live`, `/health/ready` | Açık | Canlılık ve PostgreSQL + hat verisi hazırlık kontrolü |
| `GET /openapi/v1.json` | Açık | Otomatik üretilen OpenAPI 3.2 şeması |

### SignalR Hub'ları

| Hub Yolu | İstemci | Metot / Olaylar |
|---|---|---|
| `/gps-telemetry` | Simülatör (`?routerId=...`) | İstemci → Sunucu: `ingest` (tek GPS kaydı) |
| `/feature-telemetry` | Simülatör (`?routerId=...`) | İstemci → Sunucu: `ingest` (tek RAIL kaydı) |
| `/hubs/monitoring` | React Web UI | Sunucu → İstemci push: `TrainUpdated`, `DefectsUpdated`, `DiagnosticsUpdated` (REST polling yok) |

### Uygulanan Bonus Özellikler
1. **Otomatik Cihaz Saat Sapması ve Kayma Kestirimi:** GPS–sensör saat farkı (saniye) ve kristal kayması (`ppm`) telemetriden otomatik öğrenilir, `/api/diagnostics` ve arayüz şeridinde canlı gösterilir.
2. **Gözlemlenebilirlik:** Serilog yapılandırılmış loglama ve `/health/live`, `/health/ready` uç noktaları.
3. **Kimlik Doğrulama (JWT Access + Refresh Token Rotasyonu):** PBKDF2-HMAC-SHA256 parola özetleme, refresh token yeniden kullanım tespiti ve React giriş/kayıt penceresi; otomatik değerlendirme uyumluluğu için `Auth__ProtectReadEndpoints=false` varsayılanıyla birlikte.
4. **Çoklu Dil Desteği (`TR` / `EN`):** `i18next` + `react-i18next` ile tüm arayüz bileşenlerinde anlık Türkçe/İngilizce geçişi (`localStorage` kalıcılığı).

---

## 8. Testler ve Uçtan Uca Doğrulama

### Birim Testleri ve Derleme

```bash
# Tüm .NET 11 çözümünü derle (TreatWarningsAsErrors=true)
dotnet build DsRail.slnx

# Saf Domain & Mimari koruma testlerini çalıştır (29/29 test, DB/ağ gerektirmez)
dotnet test DsRail.slnx

# Frontend tip kontrolü (TypeScript 7) ve üretim derlemesi (Vite 8 Rolldown)
cd web && npm ci && npm run build
```

Test kapsamı (`tests/DsRail.Domain.Tests/`):
- `ArchitectureGuardTests`: `Domain` katmanının sıfır dış/altyapı bağımlılığına sahip olduğunu doğrular.
- `RailLineTests` & `DomainModelTests`: Marmaray geometrisi, Haversine, `Project`/`PositionAt`, istasyon & tünel sorguları, entity ve value object değişmezleri.
- `GpsFixProcessorTests`: Aykırı değer reddi, 3-fix konsensüs toparlanması, karışık backlog ekleme, Savitzky-Golay hız.
- `ClockSyncEstimatorTests`: Bilinen offset + ppm kayma geri kazanımı ve RMS→hız kalibrasyonu.
- `TrainTrackerTests`: GPS kesintisi dead-reckoning, 12,4 km Boğaz tüneli `session_id` istasyon çapalama, kırmızı sinyal beklemesi ve `uncertaintyM` büyümesi/sıfırlanması.
- `ImpactDetectorTests`, `DefectClustererTests`, `TelemetryProcessingEngineTests`: Hız-normalize darbe tespiti, `-47,5 m` sensör farkı, sahte darbe eleme ve gerçek Marmaray hattı üzerinde 4 geçişli uçtan uca simülasyon (tünel içi kusurlar dahil).

### Canlı Simülatör Doğrulama Özeti (`docker compose up` + `ds-rail-simulator --hiz 60`)

Orijinal `ds-rail-simulator` ile birden fazla bağımsız rastgele oturumda doğrulanan sonuçlar:
- **Sıfır API / DB Hatası:** 10.000+ GPS ve 10.000+ RAIL kaydında `0` reddedilen geçerli mesaj, `0` eşzamanlılık/veritabanı hatası.
- **Saat Senkronizasyonu:** Hem negatif (`-2,48 sn / +25 ppm`) hem pozitif (`+3,63 sn / -48 ppm`) kayma senaryolarında otomatik yüksek güvenli (`~0,98`) yakınsama.
- **Kusur Doğruluğu (Boğaz Tüneli Dahil):** 12,4 km Boğaz tüneli içindeki kusurlar dahil tüm fiziksel ray kusurlarında ~0,8–14 m iki yönlü tutarlılık, tek seferlik sahte darbelerde 0 sahte pozitif.
- **Yeniden Başlatma Dayanıklılığı:** `docker compose restart api` sonrasında `12.087 GPS` + `11.605 RAIL` kaydından saat sapması ve 12/12 doğrulanmış kusur eksiksiz geri yüklendi.
- **Web Arayüzü (`http://localhost:3000`):** Gerçek tarayıcıda **0 konsol hatası**, sıfır REST polling (yalnızca `/hubs/monitoring` WebSocket push), OpenStreetMap harita katmanı, kusur detay ölçüm tablosu, TR/EN geçişi ve JWT operatör oturumu doğrulandı.

---

## 9. Varsayımlar ve Bilinen Sınırlar / Eksik Bırakılan Kısımlar

### Varsayımlar
1. **Sensör Fiziksel Konumu:** Titreşim sensörü her iki hareket yönünde de GPS anteninden **47,5 m Halkalı tarafında** konumlanmıştır (`s_sensör = s_anten - 47,5 m`).
2. **Saat Modeli:** GPS saati referans doğru saat kabul edilir; sensör saatinin başlangıç sapmasının `(-10 sn, +10 sn)` aralığında ve kaymasının doğrusal (`±150 ppm` sınırları içinde) olduğu varsayılır.
3. **Kusur Onay Eşiği:** Tek seferlik sahte darbeleri güvenilir biçimde elemek için bir kusur en az `passCount >= 2` farklı geçişte gözlemlendiğinde `GET /api/defects` listesine yükseltilir (tek geçişli darbeler veritabanında aday küme olarak tutulur ve ikinci geçişte otomatik onaylanır).
4. **Otomatik Değerlendirme Uyumluluğu:** `Auth__ProtectReadEndpoints` varsayılan olarak `false` bırakılmıştır; böylece otomatik testler ve canlı demo ek kimlik bilgisi gerektirmeden çalışır. Üretim ortamında bu bayrak `true` yapılarak okuma uçları da JWT ile korunabilir.
5. **Tek Aktif Tren:** Simülatör tek bir Marmaray treni üretir; bu nedenle `train_state_snapshots` tablosu tek aktif tren satırı (`id = 'active'`) tutar.

### Bilinçli Olarak Kapsam Dışı / Ertelenen İsteğe Bağlı Özellikler
Aşağıdaki isteğe bağlı bonus maddeleri temel gereksinimlerin ve seçili 4 bonus özelliğin (saat senkronu, gözlemlenebilirlik, JWT kimlik doğrulama, TR/EN çoklu dil) kararlılığına odaklanmak amacıyla bu sürümde uygulanmamıştır:
- **Rol/İzin Bazlı Yetkilendirme (RBAC)** ve **Çoklu Kiracılık (Multi-tenancy):** Mevcut kimlik doğrulama katmanı tek operatör rolüyle çalışır; ileride `users` ve `rail_defects` tablolarına `role`/`tenant_id` eklenerek genişletilebilir.
- **Testcontainers Entegrasyon Testleri & GitHub Actions CI:** Birim ve çok geçişli algoritmik testler `DsRail.Domain.Tests` içinde mevcuttur; canlı PostgreSQL ve SignalR uçtan uca testleri Docker Compose ile gerçekleştirilmiştir, ancak otomatik Testcontainers/CI iş akışı eklenmemiştir.
- **Çoklu Tren Filosu Desteği:** Birden fazla eşzamanlı tren izlenecekse `LiveTelemetryProcessor` ve `train_state_snapshots` yapısının `router_id` / tren kimliği bazında bölümlenmesi gerekir.
