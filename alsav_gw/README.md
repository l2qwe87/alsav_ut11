# ALSAV API Gateway

API Gateway на .NET 8 для приёма данных через внутренние endpoint’ы, кэширования остатков и отдачи клиентского API.

## Что делает сервис

1. **Внешний API** — принимает запросы клиентов по `/clientApi/*`, проверяет `X-API-Key` и отдаёт подготовленные остатки из локального кэша.
2. **Внутренний API синхронизации** — принимает данные из внешней системы через `/api/internal/v1/*` по заголовку `X-Internal-Secret`: API-ключи, готовые остатки, сырые данные для расчёта.
3. **In-memory / SQLite** — подготовленные остатки хранятся in-memory и периодически обновляются из JSON; API-ключи и сырые данные для расчёта — в SQLite.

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
| `ConnectionStrings:OneC` | `ConnectionStrings__OneC` | PostgreSQL 1С для read-only диагностики (только через секрет) |
| `OneC:Enabled` | `OneC__Enabled` | Включить read-only запросы к БД 1С |
| `OneC:MetadataPath` | `OneC__MetadataPath` | JSON с описанием таблиц/полей/запросов 1С |
| `OneC:CommandTimeoutSeconds` | `OneC__CommandTimeoutSeconds` | Таймаут запроса к БД 1С |
| `OneC:MaxRows` | `OneC__MaxRows` | Максимальное число строк на запрос к БД 1С |
| `StockCalculation:DefaultWarehouse` | `StockCalculation__DefaultWarehouse` | Склад по умолчанию для расчёта |
| `StockSeed:Enabled` | `StockSeed__Enabled` | Загрузка подготовленных остатков из JSON |
| `StockSeed:Url` | `StockSeed__Url` | URL JSON с подготовленными остатками |
| `StockSeed:TimeoutSeconds` | `StockSeed__TimeoutSeconds` | Таймаут загрузки JSON |
| `StockSeed:RefreshIntervalSeconds` | `StockSeed__RefreshIntervalSeconds` | Период проверки JSON на изменения |
| `SeqMetrics:Endpoint` | `SeqMetrics__Endpoint` | OTLP endpoint Seq для метрик |
| `SeqMetrics:ApiKey` | `SeqMetrics__ApiKey` | API-ключ Seq для метрик; без него экспорт отключён |

Для локальной отладки можно создать `appsettings.Development.private.json` (игнорируется git).

## API

### Внешние endpoint’ы (`X-API-Key`)

#### `GET /clientApi/stocks?article=...&barcode=...&name=...&limit=...&offset=0`
Возвращает заранее подготовленные остатки из `StockCacheService`. Кэш загружается из JSON при старте и периодически обновляется, если файл изменился. Расчёт по сырым данным наружу через `clientApi` не отдаётся.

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
- `alsav-seq-ingestion-key` — API-ключ Seq для отправки логов и метрик gateway (создаётся один раз в Seq: Settings → API Keys).

Если том `alsav_seq_data` уже создан с прежним `SEQ_FIRSTRUN_ADMINPASSWORD`, требование смены пароля сохранится. Чтобы применить hash и оставить пароль из секрета, удалите том и перезапустите пайплайн.

Gateway получает sink через переменные окружения: `Serilog__Using__1`, `Serilog__WriteTo__1__Name`, `Serilog__WriteTo__1__Args__serverUrl` и `Serilog__WriteTo__1__Args__apiKey`.

### Метрики в Seq

Gateway отправляет метрики в Seq по OTLP/HTTP (`http/protobuf`), отдельного endpoint `/metrics` больше нет. В рабочем окружении `Jenkinsfile.alsav_gw` передаёт контейнеру `SeqMetrics__Endpoint=http://seq/ingest/otlp/v1/metrics` и `SeqMetrics__ApiKey` из credential `alsav-seq-ingestion-key`. Экспорт выполняется каждые 10 секунд с delta temporality; тот же API-ключ Seq используется для логов и метрик.

Метрики доступны в Seq → Metrics (`http://192.168.0.2:5341/`). Полезные фильтры:

```text
@Resource.service.name = 'alsav-api-gateway'
@Scope.name = 'Alsav.ApiGateway'
client_id = 'client-metrics'
```

Доступные метрики:

- `http.server.request.count` — количество HTTP-запросов;
- `http.server.request.duration` — гистограмма времени выполнения запросов в секундах;
- `process.cpu.time` — время CPU, использованное процессом;
- `process.memory.working_set` и `process.memory.private_bytes` — потребление памяти процессом.

HTTP-метрики имеют атрибуты `http.request.method`, `http.response.status_code`, `http.route`, `client_id` и `api_key_id`. В `api_key_id` указывается ID ключа из БД, сам ключ в метрики не попадает. Для неавторизованных и остальных запросов значения меток равны `-`. В Seq можно сгруппировать метрики по `client_id` или `api_key_id` через Dimensions.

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

#### `GET /api/internal/v1/stocks/prepared`
Возвращает готовые остатки из in-memory кэша. Поддерживает фильтры `article`, `barcode`, `name` и пагинацию `limit`, `offset`. Формат ответа совпадает с `GET /clientApi/stocks`.

#### `GET /api/internal/v1/stocks/calculated`
Возвращает остатки, рассчитанные по сырым данным. Поддерживает те же фильтры и пагинацию, а также `warehouse`; если склад не указан, используется `StockCalculation:DefaultWarehouse`. Позиции без состава учитываются только при `activeOnSite: true` и `onePackage: true` в срезе остатков. Формат ответа совпадает с `GET /clientApi/stocks`.

#### `GET /api/internal/v1/stocks/difference`
Возвращает только позиции, у которых расчётный остаток отличается от готового. Сравнение выполняется по `article|characteristic|series`. Поле `difference` равно `calculatedStock - preparedStock`; если позиция есть только в одном источнике, значение другого источника равно `null`. Позиции с `difference = 0` не возвращаются, даже если они есть только в одном источнике. Поддерживает те же фильтры и пагинацию, а также необязательный `warehouse`.

#### `GET /api/internal/v1/stocks/explanation`
Раскрывает дерево расчёта остатка. Фильтры: `article`, `characteristic`, `series`, `warehouse`; пагинация `limit` (по умолчанию 100, максимум 500) и `offset`.

В ответе для каждой позиции указаны `CalculatedStock`, сырой остаток, резервы и спрос, а также вложенные `Components`. Также возвращаются `ActiveOnSite`, `OnePackage`, `IsCalculationRoot` и `ExclusionReason`: позиции без состава, не активные на сайте или не имеющие тип учёта «Одна упаковка», получают `CalculatedStock: 0` и причину исключения. Для компонентов-материалов показаны `QuantityPerUnit`, `RawInStock`, `RawAvailable` и `CanBuild`. Узлы, которых нет в сырых остатках, отмечены `IsAssemblyNode: true` и `NodeKind: "AssemblyNode"`; узлы, одновременно присутствующие в сырых остатках и имеющие состав, имеют `NodeKind: "AssemblyWithRawStock"`.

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

#### Диагностика остатков

#### `GET /api/internal/v1/diagnostics/stocks`
Собирает по ключу `article|characteristic|series` готовый остаток, расчётный остаток, разницу, объяснение расчёта и сырые строки `snapshots`, `compositions`, `movements`. Поддерживает фильтры `warehouse`, `article`, `characteristic`, `series`, `barcode` и пагинацию `limit`, `offset`.

#### `GET /api/internal/v1/diagnostics/1c/queries`
Возвращает список доступных whitelist-запросов к PostgreSQL 1С и признак `configured`.

#### `GET /api/internal/v1/diagnostics/1c/query/{name}`
Выполняет один whitelist-запрос; параметры передаются как query string, `limit` и `offset` — служебные. Формат метаданных и правила описаны в [docs/1c-raw-sync-integration.md](docs/1c-raw-sync-integration.md).

#### Raw sync для расчёта
- `POST /api/internal/v1/sync/clear` — полностью очистить сырые данные и in-memory кэш остатков, API-ключи сохранить;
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



