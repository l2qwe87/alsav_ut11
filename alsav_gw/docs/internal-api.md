# ALSAV Internal API

Документ описывает внутренние HTTP-методы ALSAV Gateway для синхронизации данных, диагностики и служебных операций.

## Базовый адрес

```text
<base-url>
```

Базовый адрес и секретный ключ выдаёт администратор сервиса.

## Аутентификация

Для методов `/api/internal/v1/*` требуется заголовок:

```http
X-Internal-Secret: <секретный ключ>
```

При отсутствии или неверном значении сервис возвращает `401 Unauthorized`.

Метод `GET /health` не требует заголовка `X-Internal-Secret`.

## Общий формат ошибок

При ошибке сервис возвращает JSON:

```json
{
  "error": "Invalid or missing X-Internal-Secret header",
  "details": "..."
}
```

Поля:

| Поле | Тип | Описание |
|---|---|---|
| `error` | string | Краткое описание ошибки |
| `details` | string \| null | Дополнительные сведения (например, ошибки валидации) |
| `traceId` | string \| null | Идентификатор запроса (может присутствовать в ответах с трассировкой) |

## Health

### `GET /health`

Проверка состояния сервиса.

Ответ `200 OK`:

```json
{
  "status": "Healthy",
  "stocksLastUpdate": "2026-11-29T18:34:03.0765765+00:00",
  "stocksCount": 1234,
  "apiKeysLastSync": "2026-11-29T18:30:00+00:00",
  "apiKeysCount": 10
}
```

| Поле | Тип | Описание |
|---|---|---|
| `status` | string | Статус сервиса |
| `stocksLastUpdate` | datetime \| null | Время последнего обновления остатков в кэше |
| `stocksCount` | int | Количество позиций остатков в кэше |
| `apiKeysLastSync` | datetime \| null | Время последней успешной синхронизации API-ключей |
| `apiKeysCount` | int | Количество API-ключей в кэше |

## Синхронизация подготовленных остатков

### `POST /api/internal/v1/sync/stocks`

Загружает готовые остатки в in-memory кэш. Переданные данные полностью заменяют текущий кэш остатков.

Тело запроса: JSON-массив объектов `StockItem`.

```json
[
  {
    "series": "GLOSS LINE",
    "barcode": "2010418437723",
    "article": "9НП.005.22П",
    "unit": "шт",
    "name": "9НП.005.22П Пенал высокий со стеклом (400*450*2045), правый",
    "characteristic": "NEW белый премиум",
    "price": 15436,
    "type": "Пеналы",
    "stock": 3
  }
]
```

Поля `StockItem`:

| Поле | Тип | Обязательное | Описание |
|---|---|---:|---|
| `series` | string | нет | Серия |
| `barcode` | string | нет | Штрихкод |
| `article` | string | да | Артикул |
| `unit` | string | да | Единица измерения |
| `name` | string | да | Наименование |
| `characteristic` | string | нет | Характеристика |
| `price` | number | нет | Цена |
| `type` | string | да | Вид номенклатуры |
| `stock` | number | нет | Остаток |

Ответ `200 OK`:

```json
{
  "success": true,
  "count": 1,
  "timestamp": "2026-11-29T18:34:03.0765765+00:00"
}
```

Ошибки:
- `400 Bad Request` — пустой payload или ошибки валидации (`Article`, `Name`, `Unit`, `Type` обязательны).
- `401 Unauthorized` — неверный `X-Internal-Secret`.

## Синхронизация сырых данных

Общие правила:
- Заголовок `X-Internal-Secret` обязателен.
- Тело запроса — непустой JSON-массив.
- Поле `warehouse` берётся из первого элемента массива; перед загрузкой существующие данные по этому складу удаляются.
- Успешный ответ имеет формат `SyncRawDataResponse`.

Ответ `200 OK`:

```json
{
  "success": true,
  "count": 100,
  "timestamp": "2026-11-29T18:34:03.0765765+00:00"
}
```

### `POST /api/internal/v1/sync/clear`

Очищает все сырые данные (`stock_snapshots`, `stock_movements`, `product_compositions`) и очищает in-memory кэш подготовленных остатков.

Тело запроса не требуется.

Ответ `200 OK`: `success`, `count` — общее количество удалённых записей, `timestamp`.

### `POST /api/internal/v1/sync/stock-snapshot`

Загружает снимок остатков для склада. Перед загрузкой удаляет существующие снимки и движения по складу из первого элемента.

Тело запроса: JSON-массив `StockSnapshotItem`.

| Поле | Тип | Обязательное | Описание |
|---|---|---:|---|
| `snapshotDate` | datetime | да | Дата/время снимка |
| `warehouse` | string | нет | Склад |
| `series` | string | нет | Серия |
| `barcode` | string | нет | Штрихкод |
| `article` | string | да | Артикул |
| `unit` | string | нет | Единица измерения |
| `name` | string | да | Наименование |
| `characteristic` | string | нет | Характеристика |
| `price` | number | нет | Цена |
| `type` | string | нет | Вид номенклатуры |
| `activeOnSite` | bool \| null | нет | Признак активности на сайте |
| `onePackage` | bool \| null | нет | Признак «одна упаковка» |
| `inStock` | number | нет | В наличии |
| `reservedInWarehouse` | number | нет | Резерв на складе |
| `reservedForOrder` | number | нет | Резерв под заказ |
| `paidUnsecuredDemand` | number | нет | Оплаченный необеспеченный спрос |

### `POST /api/internal/v1/sync/stock-movements`

Загружает движения остатков для склада. Перед загрузкой удаляет существующие движения по складу из первого элемента.

Тело запроса: JSON-массив `StockMovementItem`.

| Поле | Тип | Обязательное | Описание |
|---|---|---:|---|
| `period` | datetime | да | Период движения |
| `warehouse` | string | нет | Склад |
| `article` | string | да | Артикул |
| `characteristic` | string | нет | Характеристика |
| `series` | string | нет | Серия |
| `inStockDelta` | number | нет | Изменение наличия |
| `reservedInWarehouseDelta` | number | нет | Изменение резерва на складе |
| `reservedForOrderDelta` | number | нет | Изменение резерва под заказ |
| `paidUnsecuredDemandDelta` | number | нет | Изменение оплаченного необеспеченного спроса |

### `POST /api/internal/v1/sync/product-compositions`

Загружает составы изделий для склада. Перед загрузкой удаляет существующие составы по складу из первого элемента.

Тело запроса: JSON-массив `ProductCompositionItem`.

| Поле | Тип | Обязательное | Описание |
|---|---|---:|---|
| `productArticle` | string | да | Артикул изделия |
| `productCharacteristic` | string | нет | Характеристика изделия |
| `productSeries` | string | нет | Серия изделия |
| `componentArticle` | string | да | Артикул компонента |
| `componentCharacteristic` | string | нет | Характеристика компонента |
| `componentSeries` | string | нет | Серия компонента |
| `warehouse` | string | нет | Склад |
| `quantityPerUnit` | number | да | Количество компонента на единицу изделия (`> 0`) |
| `isMaterial` | bool | нет | Признак материала |
| `isSemiFinished` | bool | нет | Признак полуфабриката |

## Чтение остатков

Все методы требуют `X-Internal-Secret`.

### `GET /api/internal/v1/stocks/prepared`

Возвращает подготовленные остатки из in-memory кэша.

Параметры запроса:

| Параметр | Тип | Описание |
|---|---|---|
| `article` | string | Фильтр по артикулу (подстрока, без учёта регистра) |
| `barcode` | string | Фильтр по штрихкоду (подстрока, без учёта регистра) |
| `name` | string | Фильтр по наименованию (подстрока, без учёта регистра) |
| `limit` | int | Размер страницы, по умолчанию `1000`, максимум `5000` |
| `offset` | int | Смещение, по умолчанию `0` |

Ответ `200 OK` (`StocksResponse`):

```json
{
  "data": [ /* StockItem[] */ ],
  "total": 100,
  "lastUpdate": "2026-11-29T18:34:03.0765765+00:00"
}
```

### `GET /api/internal/v1/stocks/calculated`

Возвращает рассчитанные остатки по сырым данным.

Параметры запроса: те же, что у `prepared`, плюс:

| Параметр | Тип | Описание |
|---|---|---|
| `warehouse` | string | Склад; если не указан, используется склад по умолчанию из конфигурации |

Ответ `200 OK`: `StocksResponse` (`lastUpdate` — время формирования ответа).

### `GET /api/internal/v1/stocks/difference`

Возвращает расхождения между подготовленными и рассчитанными остатками.

Параметры запроса: те же, что у `calculated`.

Ответ `200 OK`:

```json
{
  "data": [
    {
      "article": "9НП.005.22П",
      "characteristic": "NEW белый премиум",
      "series": "GLOSS LINE",
      "barcode": "2010418437723",
      "unit": "шт",
      "name": "...",
      "type": "Пеналы",
      "price": 15436,
      "preparedStock": 3,
      "calculatedStock": 2,
      "difference": -1
    }
  ],
  "total": 1,
  "preparedCount": 100,
  "calculatedCount": 100,
  "preparedLastUpdate": "2026-11-29T18:34:03.0765765+00:00",
  "calculatedAt": "2026-11-29T18:40:00+00:00"
}
```

В `data` попадают только позиции, где `difference != 0`.

### `GET /api/internal/v1/stocks/explanation`

Возвращает объяснение расчёта остатков по позициям.

Параметры запроса:

| Параметр | Тип | Описание |
|---|---|---|
| `article` | string | Фильтр по артикулу (подстрока) |
| `characteristic` | string | Фильтр по характеристике (подстрока) |
| `series` | string | Фильтр по серии (подстрока) |
| `warehouse` | string | Склад; если не указан, используется склад по умолчанию |
| `limit` | int | Размер страницы, по умолчанию `100`, максимум `500` |
| `offset` | int | Смещение, по умолчанию `0` |

Ответ `200 OK`:

```json
{
  "warehouse": "Склад адресного хранения",
  "snapshotDate": "2026-11-29T00:00:00+00:00",
  "data": [ /* StockCalculationExplanationItem[] */ ],
  "total": 10,
  "limit": 100,
  "offset": 0
}
```

`StockCalculationExplanationItem` содержит исходные поля позиции, рассчитанный остаток, признаки (`activeOnSite`, `onePackage`, `isCalculationRoot`), причину исключения (`exclusionReason`) и дерево расчёта (`calculation`).

`StockCalculationNode`:

| Поле | Тип | Описание |
|---|---|---|
| `article` | string | Артикул |
| `characteristic` | string | Характеристика |
| `series` | string | Серия |
| `name` | string | Наименование |
| `unit` | string | Единица |
| `quantityPerUnit` | number | Количество на единицу |
| `rawInStock` | number | Исходное наличие |
| `rawReservedInWarehouse` | number | Исходный резерв на складе |
| `rawReservedForOrder` | number | Исходный резерв под заказ |
| `rawDemand` | number | Исходный спрос |
| `rawAvailable` | number | Исходная доступность |
| `effectiveAvailable` | number | Эффективная доступность |
| `fromSelf` | number | Вклад собственной доступности |
| `fromComponents` | number | Вклад компонентов |
| `canBuild` | number | Возможность сборки |
| `hasRawSnapshot` | bool | Есть сырой снимок |
| `isAssemblyNode` | bool | Узел сборки |
| `cycleDetected` | bool | Обнаружен цикл |
| `nodeKind` | string | Тип узла |
| `components` | array | Дочерние узлы (`StockCalculationNode[]`) |

## Диагностика остатков

### `GET /api/internal/v1/diagnostics/stocks`

Возвращает диагностическую информацию по позициям: подготовленный/рассчитанный остаток, расхождение, снимки, составы и движения.

Параметры запроса:

| Параметр | Тип | Описание |
|---|---|---|
| `warehouse` | string | Склад; если не указан, используется склад по умолчанию |
| `article` | string | Фильтр по артикулу (подстрока) |
| `characteristic` | string | Фильтр по характеристике (подстрока) |
| `series` | string | Фильтр по серии (подстрока) |
| `barcode` | string | Фильтр по штрихкоду (подстрока) |
| `limit` | int | Размер страницы, по умолчанию `50`, максимум `200` |
| `offset` | int | Смещение, по умолчанию `0` |

Ответ `200 OK` (`StockDiagnosticsResponse`): `warehouse`, `snapshotDate`, `preparedLastUpdate`, `data`, `total`, `limit`, `offset`.

`StockDiagnosticsItem` содержит ключ позиции, prepared/calculated/difference, признак корня расчёта, причину исключения, дерево расчёта и массивы `snapshots`, `compositions`, `movements`.

## Диагностика 1С

Методы доступны только при настроенном подключении к БД 1С (`ConnectionStrings:OneCDb`).

### `GET /api/internal/v1/diagnostics/1c/queries`

Возвращает список доступных диагностических запросов.

Ответ `200 OK`:

```json
{
  "configured": true,
  "data": [
    {
      "name": "query-name",
      "description": "...",
      "parameters": ["warehouse", "article"],
      "requiredParameters": ["warehouse"]
    }
  ]
}
```

### `GET /api/internal/v1/diagnostics/1c/query/{name}`

Выполняет диагностический запрос по имени.

Параметры:

| Параметр | Где | Тип | Описание |
|---|---|---|---|
| `name` | path | string | Имя запроса |
| `limit` | query | int | Размер страницы, по умолчанию `100`, максимум `500` |
| `offset` | query | int | Смещение, по умолчанию `0` |
| остальные | query | string | Параметры конкретного запроса (см. `/queries`) |

Ответ `200 OK`:

```json
{
  "query": "query-name",
  "rows": [
    { "column1": "value", "column2": 123 }
  ],
  "count": 1,
  "limit": 100,
  "offset": 0
}
```

Ошибки:
- `400 Bad Request` — неизвестный запрос или некорректные параметры.
- `503 Service Unavailable` — диагностика 1С не настроена или ошибка выполнения запроса.

## Управление API-ключами клиентского API

Все методы требуют `X-Internal-Secret`.

### `GET /api/internal/v1/api-keys`

Возвращает список API-ключей.

Ответ `200 OK`:

```json
{
  "data": [
    {
      "key": "secret-key",
      "clientId": "client-1",
      "createdAt": "2026-11-29T18:30:00+00:00"
    }
  ],
  "total": 1
}
```

### `POST /api/internal/v1/api-keys`

Добавляет или обновляет ключи (upsert).

Тело запроса: JSON-массив `ApiKeyItem`.

| Поле | Тип | Обязательное | Описание |
|---|---|---:|---|
| `key` | string | да | API-ключ |
| `clientId` | string | да | Идентификатор клиента |
| `createdAt` | datetime | да | Дата создания/регистрации |

Ответ `200 OK`: `SyncRawDataResponse`.

### `PUT /api/internal/v1/api-keys`

Полностью заменяет набор API-ключей.

Тело запроса: JSON-массив `ApiKeyItem` (может быть пустым массивом для полной очистки, но поле payload не должно быть `null`).

Ответ `200 OK`: `SyncRawDataResponse`.

### `DELETE /api/internal/v1/api-keys`

Удаляет API-ключ.

Тело запроса:

```json
{
  "key": "secret-key"
}
```

Ответы:
- `200 OK` — операция идемпотентна: если ключ существовал, он удалён (`count = 1`); если ключа уже нет, ответ тоже `200 OK` (`count = 0`).
- `400 Bad Request` — не указан `key`.

## Swagger

Внутренний и внешний API доступны в Swagger UI:

```text
<base-url>/swagger
```

JSON-спецификация внутреннего API:

```text
<base-url>/swagger/internal/swagger.json
```
