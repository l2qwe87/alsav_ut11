# ALSAV API Gateway

API Gateway на .NET 8 для приёма данных через внутренние endpoint’ы, кэширования остатков и отдачи клиентского API.

## Что делает сервис

1. **Внешний API** — принимает запросы клиентов по `/clientApi/*`, проверяет `X-API-Key` и отдаёт остатки из локального кэша.
2. **Внутренний API синхронизации** — принимает данные из внешней системы через `/api/internal/v1/*` по заголовку `X-Internal-Secret`: API-ключи, готовые остатки, сырые данные для расчёта.
3. **In-memory / SQLite** — остатки хранятся in-memory; API-ключи и сырые данные для расчёта — в SQLite.

## Архитектура

```text
┌──────────────────────────────────────────────────────────────┐
│                        ALSAV API Gateway                     │
│                                                              │
│  /clientApi/stocks              [X-API-Key]               │
│            │                                                 │
│            ▼                                                 │
│      Stock cache / calculation                             │
│                                                              │
│  /api/internal/v1/api-keys        [X-Internal-Secret]       │
│  /api/internal/v1/sync/stocks   [X-Internal-Secret]       │
│  /api/internal/v1/sync/*          [X-Internal-Secret]       │
│            │                                                 │
│            ▼                                                 │
│      SQLite (api_keys, raw data)                             │
└──────────────────────────────────────────────────────────────┘
```

## Структура проекта

```text
alsav_gw/
├── src/
│   ├── Alsav.ApiGateway/
│   │   ├── Configuration/
│   │   │   ├── StockCalculationSettings.cs
│   │   │   └── InternalApiSettings.cs
│   │   ├── Controllers/
│   │   │   ├── External/
│   │   │   │   └── StocksController.cs
│   │   │   ├── Internal/
│   │   │   │   ├── ApiKeysSyncController.cs
│   │   │   │   ├── RawDataSyncController.cs
│   │   │   │   └── SyncController.cs
│   │   │   └── HealthController.cs
│   │   ├── Data/
│   │   ├── Middleware/
│   │   ├── Models/
│   │   ├── Services/
│   │   ├── appsettings.json
│   │   ├── Dockerfile
│   │   └── Program.cs
│   └── Alsav.ApiGateway.Tests/
├── docs/
│   └── 1c-raw-sync-integration.md
├── docker-compose.yml
├── Alsav.ApiGateway.sln
└── README.md
```

## Быстрый старт

### Docker Compose

```bash
cd alsav_gw
docker compose up -d --build
```

После запуска:

- Gateway: `http://localhost:5000`
- Swagger UI: `http://localhost:5000/swagger`
- Внешний Swagger UI: `http://localhost:5000/clientApi/swagger`
- Health: `http://localhost:5000/health`

### Локальный запуск

```bash
cd alsav_gw
dotnet restore
dotnet run --project src/Alsav.ApiGateway/Alsav.ApiGateway.csproj
```

## Конфигурация

| Параметр | Переменная окружения | Назначение |
|---|---|---|
| `InternalApi:SecretKey` | `InternalApi__SecretKey` | Секрет для внутренних endpoint’ов (`X-Internal-Secret`) |
| `ConnectionStrings:GatewayDb` | `ConnectionStrings__GatewayDb` | SQLite БД (`api_keys`, сырые данные) |
| `StockCalculation:DefaultWarehouse` | `StockCalculation__DefaultWarehouse` | Склад по умолчанию для расчёта |

Для локальной отладки можно создать `appsettings.Development.private.json` (игнорируется git).

## API

### Внешние endpoint’ы (`X-API-Key`)

#### `GET /clientApi/stocks?article=...&barcode=...&name=...&limit=...&offset=0`
Возвращает остатки. Если есть сырые срезы/обороты в SQLite (`stock_snapshots` + `stock_movements`), выполняется расчёт; иначе возвращаются заранее подготовленные остатки из `StockCacheService`.

### Trace id и логирование

Каждый ответ gateway содержит заголовки `X-Trace-Id` и `trace_id` с идентификатором запроса. Этот же идентификатор пишется в логи Serilog и дублируется в поле `traceId` ошибочных ответов.

Клиент может передать свой `X-Trace-Id` (строку до 128 символов из букв, цифр, `-`, `_`, `.`, `:`). Если заголовок отсутствует или некорректен, gateway создаёт новый trace id. Заголовки документированы в Swagger для всех операций.

Поиск в логах Docker:

```bash
docker logs alsav-api-gateway 2>&1 | grep "<trace_id>"
```

### Seq и Jenkins

В рабочем окружении логи дополнительно отправляются в Seq (`Serilog.Sinks.Seq`). Контейнер Seq поднимается пайплайном `Jenkinsfile.alsav_gw` в сети `alsav_net`, данные хранятся в Docker volume `alsav_seq_data`.

Seq доступен в LAN сервера по адресу `http://192.168.0.2:5341/`: пайплайн публикует порт только на интерфейсе `192.168.0.2`. Через nginx Seq не проксируется; для gateway внутри Docker сети остаётся адрес `http://seq` (сетевой alias контейнера `alsav-seq`). Поиск по trace id:

```text
TraceId = "<trace_id>"
```

Для Jenkins нужны два string credential:

- `alsav-seq-admin-password` — пароль администратора Seq; Jenkins превращает его в hash и передаёт `SEQ_FIRSTRUN_ADMINPASSWORDHASH`, поэтому Seq не требует смену пароля при первом входе;
- `alsav-seq-ingestion-key` — API-ключ Seq для отправки логов gateway (создаётся один раз в Seq: Settings → API Keys).

Если том `alsav_seq_data` уже создан с прежним `SEQ_FIRSTRUN_ADMINPASSWORD`, требование смены пароля сохранится. Чтобы применить hash и оставить пароль из секрета, удалите том и перезапустите пайплайн.

Gateway получает sink через переменные окружения: `Serilog__Using__1`, `Serilog__WriteTo__1__Name`, `Serilog__WriteTo__1__Args__serverUrl` и `Serilog__WriteTo__1__Args__apiKey`.

### Метрики Prometheus

Gateway публикует метрики в формате Prometheus по адресу `http://192.168.0.2:5080/metrics`. Nginx этот путь не проксирует, метрики доступны только на порту gateway.

Доступные метрики:

- `http_requests_received_total` — количество запросов с метками `code`, `method`, `controller`, `action`, `endpoint`; коды группируются как `2xx`/`4xx`/`5xx`;
- `http_request_duration_seconds_bucket` / `_sum` / `_count` — гистограмма времени выполнения запросов;
- `http_requests_in_progress` — количество активных запросов;
- `process_cpu_seconds_total` — процессное время CPU;
- `process_working_set_bytes` и `process_private_memory_bytes` — потребление памяти процессом.

Для `/clientApi/*` в HTTP-метрики добавлены метки `client_id` и `api_key_id`. В `api_key_id` указывается ID ключа из БД, сам ключ в метрики не попадает. Для неавторизованных и остальных запросов значения меток равны `-`.

Примеры запросов Prometheus:

```promql
sum by (client_id) (rate(http_requests_received_total{client_id!="-"}[5m]))
sum by (client_id, api_key_id) (rate(http_requests_received_total[5m]))
histogram_quantile(0.95, sum by (le, client_id) (rate(http_request_duration_seconds_bucket{client_id!="-"}[5m])))
rate(process_cpu_seconds_total[5m])
process_working_set_bytes
```

### Внутренние endpoint’ы (`X-Internal-Secret`)

#### `POST /api/internal/v1/sync/stocks`
Принимает полный снимок готовых остатков и атомарно заменяет in-memory кэш.

```json
[
  {
    "series": "",
    "barcode": "4600000000010",
    "article": "ALS-001",
    "unit": "шт",
    "name": "Товар 1",
    "characteristic": "",
    "price": 1250.50,
    "type": "Готовая продукция",
    "stock": 15
  }
]
```

#### `GET /api/internal/v1/api-keys`
Возвращает список API-ключей.

#### `POST /api/internal/v1/api-keys`
Добавляет/обновляет ключи (upsert).

```json
[
  { "key": "client-key", "clientId": "client-001", "createdAt": "2026-11-22T00:00:00Z" }
]
```

#### `PUT /api/internal/v1/api-keys`
Полностью заменяет список ключей.

#### `DELETE /api/internal/v1/api-keys`
Удаляет ключ: `{ "key": "client-key" }`.

#### Raw sync для расчёта
- `POST /api/internal/v1/sync/product-compositions`
- `POST /api/internal/v1/sync/stock-snapshot`
- `POST /api/internal/v1/sync/stock-movements`

Подробности: [docs/1c-raw-sync-integration.md](docs/1c-raw-sync-integration.md).

## Health

`GET /health` — проверка живости и базовая статистика кэша.

## Тесты

```bash
cd alsav_gw
dotnet test Alsav.ApiGateway.sln
```



