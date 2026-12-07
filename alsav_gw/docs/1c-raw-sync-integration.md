# ALSAV Gateway: интеграция сырых данных для расчёта остатков

Документ описывает внутренние endpoint’ы `alsav_gw` для загрузки сырых данных. Существующие endpoint’ы не меняются:

- `POST /api/internal/v1/sync/stocks` — загрузка готовых остатков в in-memory кэш
- `GET /clientApi/stocks` — отдаёт только подготовленные остатки из in-memory кэша (seed/загрузка), расчётные сырые данные наружу не отдаёт

Сырые endpoint’ы используются для расчёта “остатков для клиента” по формуле: **возможность собрать** = минимум по компонентам `FLOOR((ДоступноКомпонента - ВЗаказеОплаченоНеОбеспечено) / КоличествоНаЕдиницу)`. Для позиций без состава gateway учитывает сырой остаток только при `activeOnSite = true` **и** `onePackage = true` (аналог `UNION ALL` с `1 КАК КоличествоУпаковок` в исходном запросе 1С). Результат отдаётся внешним методом `GET /clientApi/stocks` (контракт ответа `StocksResponse`).

## Общие правила

- Базовый URL: внутренний адрес gateway.
- Аутентификация: заголовок `X-Internal-Secret: <InternalApi:SecretKey>`.
- Формат: `Content-Type: application/json; charset=utf-8`.
- Кодировка: UTF-8.
- Даты: ISO 8601 (`2026-11-21T10:00:00Z` или с offset).
- Числа: decimal, разделитель `.` в JSON.
- Стратегия загрузки: **полная замена** данных в разрезе `warehouse` (склада). При загрузке среза/движений/состава по складу все ранее имеющиеся строки этого склада удаляются и записываются новые.
- Рекомендуемый порядок загрузки: 1) `product-compositions`, 2) `stock-snapshot`, 3) `stock-movements`.

## 1. Загрузка состава изделий

`POST /api/internal/v1/sync/product-compositions`

Тело: JSON-массив объектов:

| Поле | Тип | Обяз. | Описание |
|---|---|---:|---|
| `productArticle` | string | да | Артикул товара (собираемое изделие) |
| `productCharacteristic` | string | нет | Характеристика товара |
| `productSeries` | string | нет | Серия товара (если используется) |
| `componentArticle` | string | да | Артикул компонента/материала |
| `componentCharacteristic` | string | нет | Характеристика компонента |
| `componentSeries` | string | нет | Серия компонента |
| `warehouse` | string | нет* | Склад, для которого валиден состав. Рекомендуется передавать явно: `"Склад адресного хранения"` |
| `quantityPerUnit` | decimal | да | Количество компонента на 1 единицу товара (`> 0`) |
| `isMaterial` | bool | нет | Признак материала |
| `isSemiFinished` | bool | нет | Признак полуфабриката |

Пример:
```json
[
  {
    "productArticle": "PRD-001",
    "productCharacteristic": "",
    "productSeries": "",
    "componentArticle": "CMP-010",
    "componentCharacteristic": "",
    "componentSeries": "",
    "warehouse": "Склад адресного хранения",
    "quantityPerUnit": 2,
    "isMaterial": false,
    "isSemiFinished": false
  }
]
```

Ответ `200 OK`:
```json
{ "success": true, "count": 1, "timestamp": "2026-11-21T10:00:00+00:00" }
```

## 2. Загрузка среза остатков

`POST /api/internal/v1/sync/stock-snapshot`

Срез — состояние на дату/время `snapshotDate`. При загрузке среза по складу также очищаются движения этого склада (чтобы не суммировать старые дельты по новому срезу).

Минимально нужны поля, участвующие в расчёте доступности:

`Доступно = InStock - ReservedInWarehouse - ReservedForOrder`

`ВЗаказеОплаченоНеОбеспечено` хранится как `PaidUnsecuredDemand` (дельта `НеОбеспечено`).

| Поле | Тип | Обяз. | Описание |
|---|---|---:|---|
| `snapshotDate` | datetime | да | Дата/время среза |
| `warehouse` | string | нет* | Склад. Рекомендуется `"Склад адресного хранения"` |
| `article` | string | да | Артикул номенклатуры |
| `characteristic` | string | нет | Характеристика |
| `series` | string | нет | Серия |
| `barcode` | string | нет | Штрихкод |
| `name` | string | да | Наименование |
| `unit` | string | нет | Единица измерения |
| `type` | string | нет | Вид номенклатуры (не путать с реквизитом `Тип складского учета`) |
| `price` | decimal | нет | Отпускная цена |
| `activeOnSite` | bool | да | `true`, если у номенклатуры дополнительный реквизит `Активность на сайте` = `Да`; иначе `false` |
| `onePackage` | bool | да | `true`, если у номенклатуры дополнительный реквизит `Тип складского учета` = `Одна упаковка`; иначе `false` |
| `inStock` | decimal | да | В наличии (остаток) |
| `reservedInWarehouse` | decimal | да | В резерве в складе |
| `reservedForOrder` | decimal | да | В резерве под заказ |
| `paidUnsecuredDemand` | decimal | да | В заказе оплачен, но не обеспечен (потребность, уменьшающая возможность собрать) |

Пример:
```json
[
  {
    "snapshotDate": "2026-11-21T08:00:00Z",
    "warehouse": "Склад адресного хранения",
    "article": "CMP-010",
    "characteristic": "",
    "series": "",
    "barcode": "4600000000010",
    "name": "Компонент 010",
    "unit": "шт",
    "type": "Товар",
    "price": 100.00,
    "activeOnSite": true,
    "onePackage": true,
    "inStock": 10,
    "reservedInWarehouse": 1,
    "reservedForOrder": 2,
    "paidUnsecuredDemand": 0
  }
]
```

### 1.1. Маппинг признаков из 1С

Программисту 1С нужно добавить в выборку `ПолучитьВыборкуСрезаОстатков` (общий модуль `алсав_СинхронизацияОстатков`) два признака по номенклатуре из среза остатков:

- `activeOnSite` — `ИСТИНА`, если у строки `Справочник.Номенклатура` есть дополнительный реквизит со свойством `Активность на сайте` и значением `Да`;
- `onePackage` — `ИСТИНА`, если у строки `Справочник.Номенклатура` есть дополнительный реквизит со свойством `Тип складского учета` и значением `Одна упаковка`.

Реквизиты нужно добавить в `ВЫБРАТЬ` и `СГРУППИРОВАТЬ ПО` функции `ПолучитьВыборкуСрезаОстатков`, а в процедуре `ЗагрузитьСрезОстатков` (после `"type"` / `"price"`) вставить в `Элемент` поля `activeOnSite` и `onePackage` с булевыми значениями из выборки. Поля обязательные: если их нет или они равны `Ложь`, gateway не будет учитывать позицию без состава как товар «одна упаковка».

Пример добавления в запрос среза:

```
ВЫБРАТЬ
	...
	ВЫБОР
		КОГДА ДР_АктивностьНаСайте.Значение.Наименование = "Да" ТОГДА ИСТИНА
		ИНАЧЕ ЛОЖЬ
	КОНЕЦ КАК ActiveOnSite,
	ВЫБОР
		КОГДА ДР_ТипСкладскогоУчета.Значение.Наименование = "Одна упаковка" ТОГДА ИСТИНА
		ИНАЧЕ ЛОЖЬ
	КОНЕЦ КАК OnePackage,
	...
ИЗ
	(ВнутреннийЗапрос) КАК Данные
	...
	ЛЕВОЕ СОЕДИНЕНИЕ Справочник.Номенклатура.ДополнительныеРеквизиты КАК ДР_АктивностьНаСайте
		ПО ДР_АктивностьНаСайте.Ссылка = НоменклатураСправочник.Ссылка
			И ДР_АктивностьНаСайте.Свойство.Заголовок = "Активность на сайте"
	ЛЕВОЕ СОЕДИНЕНИЕ Справочник.Номенклатура.ДополнительныеРеквизиты КАК ДР_ТипСкладскогоУчета
		ПО ДР_ТипСкладскогоУчета.Ссылка = НоменклатураСправочник.Ссылка
			И ДР_ТипСкладскогоУчета.Свойство.Заголовок = "Тип складского учета"
СГРУППИРОВАТЬ ПО
	...
	ДР_АктивностьНаСайте.Значение.Наименование,
	ДР_ТипСкладскогоУчета.Значение.Наименование
```

В `ЗагрузитьСрезОстатков`:

```
Элемент.Вставить("activeOnSite", Строка.ActiveOnSite);
Элемент.Вставить("onePackage", Строка.OnePackage);
```

Важно:

- `type` — это `ВидНоменклатуры`, он не заменяет `onePackage`.
- Строки состава по-прежнему передаются только с `ЭтоМатериалы = Ложь` и `ЭтоПолуфабрикат = Ложь`, как в исходном запросе прайса.
- Материалы и компоненты должны передаваться в срезе остатков с `activeOnSite = false`, `onePackage = false`; это не мешает их использованию в составе, но исключает их как самостоятельные товары в расчёте.
- Gateway и 1С нужно обновлять вместе: до обновления 1С новые поля будут отсутствовать, и расчётные остатки для позиций без состава станут нулевыми.

## 3. Загрузка движений к срезу

`POST /api/internal/v1/sync/stock-movements`

Движения — это дельты с даты `snapshotDate` по текущий момент (или по момент выгрузки). Gateway суммирует дельты по ключу `warehouse+article+characteristic+series`.

| Поле | Тип | Обяз. | Описание |
|---|---|---:|---|
| `period` | datetime | да | Дата/время движения/регистрации |
| `warehouse` | string | нет* | Склад |
| `article` | string | да | Артикул |
| `characteristic` | string | нет | Характеристика |
| `series` | string | нет | Серия |
| `inStockDelta` | decimal | да | Дельта остатка (`+приход`, `-расход`) |
| `reservedInWarehouseDelta` | decimal | да | Дельта резерва в складе |
| `reservedForOrderDelta` | decimal | да | Дельта резерва под заказ |
| `paidUnsecuredDemandDelta` | decimal | да | Дельта оплаченого необеспеченого потребности |

Пример:
```json
[
  {
    "period": "2026-11-21T09:30:00Z",
    "warehouse": "Склад адресного хранения",
    "article": "CMP-010",
    "characteristic": "",
    "series": "",
    "inStockDelta": -2,
    "reservedInWarehouseDelta": 0,
    "reservedForOrderDelta": -1,
    "paidUnsecuredDemandDelta": 0
  }
]
```

## 3.1. Полная очистка данных перед загрузкой

`POST /api/internal/v1/sync/clear`

Очищает **все** данные, участвующие в расчёте остатков:

- `stock_snapshots`, `stock_movements`, `product_compositions` в SQLite;
- in-memory кэш готовых остатков `StockCacheService`.

API-ключи (`api_keys` и in-memory `ApiKeyCacheService`) **не очищаются**.

```bash
curl -X POST 'http://192.168.0.2:5080/api/internal/v1/sync/clear' \
  -H 'X-Internal-Secret: <SECRET>'
```

Ответ `200 OK`:

```json
{ "success": true, "count": 123, "timestamp": "2026-11-29T19:40:00+00:00" }
```

`count` — общее число удалённых строк из трёх таблиц. Метод рекомендуется вызывать перед полной загрузкой данных из 1С, особенно если 1С выгружает несколько складов или в БД могли остаться строки от предыдущих загрузок.

## 4. Проверка результата

Внешний endpoint (для клиентов, требует `X-API-Key` как обычный `/clientApi/*`):

`GET /clientApi/stocks?limit=1000&offset=0`

Ответ:

```json
{
  "data": [
    {
      "series": "",
      "barcode": "4600000000010",
      "article": "PRD-001",
      "unit": "шт",
      "name": "Изделие 001",
      "characteristic": "",
      "price": 1000.0,
      "type": "Товар",
      "stock": 3
    }
  ],
  "total": 1,
  "lastUpdate": "2026-11-21T10:00:00+00:00"
}
```

`stock` = рассчитанная **возможность собрать** (не физический остаток склада).

Для раздельной проверки источников используйте внутренние endpoint’ы с `X-Internal-Secret`:

- `GET /api/internal/v1/stocks/prepared?limit=1000&offset=0` — готовые остатки из кэша;
- `GET /api/internal/v1/stocks/calculated?limit=1000&offset=0` — расчёт по сырым данным;
- `GET /api/internal/v1/stocks/calculated?warehouse=Склад%20адресного%20хранения` — расчёт для указанного склада;
- `GET /api/internal/v1/stocks/difference` — только позиции, у которых расчётный остаток отличается от готового;
- `GET /api/internal/v1/stocks/explanation?article=PRD-001` — дерево расчёта остатка с составом и сырыми остатками материалов.

Первые два метода поддерживают фильтры `article`, `barcode`, `name` и возвращают формат `StocksResponse`, такой же как у внешнего endpoint’а. Метод `difference` сравнивает позиции по `article|characteristic|series` и возвращает `preparedStock`, `calculatedStock` и `difference = calculatedStock - preparedStock`. Если позиция есть только в одном источнике, значение другого источника равно `null`. Позиции с `difference = 0` не возвращаются, даже если они есть только в одном источнике.

Метод `explanation` поддерживает фильтры `article`, `characteristic`, `series`, `warehouse`. Для каждого узла дерева возвращаются сырой остаток, резервы, спрос, доступное количество и вложенные компоненты. Материалы имеют `NodeKind: "Material"`. Узлы, которых нет в сырых остатках, отмечены `NodeKind: "AssemblyNode"` и `IsAssemblyNode: true`; узлы, для которых есть и сырой остаток, и состав, отмечены `NodeKind: "AssemblyWithRawStock"`.

В ответе `explanation` на уровне позиции возвращаются `activeOnSite`, `onePackage`, `isCalculationRoot` и `exclusionReason`. Если позиция без состава не активна на сайте или не имеет тип учёта «Одна упаковка», она показывается с `isCalculationRoot: false`, `calculatedStock: 0` и причиной исключения в `exclusionReason`.

## 5. Диагностика расхождений в gateway

Внутренний endpoint с `X-Internal-Secret`:

`GET /api/internal/v1/diagnostics/stocks?warehouse=...&article=...&characteristic=...&series=...&barcode=...&limit=50&offset=0`

Возвращает одну страницу, в которой для каждого ключа `article|characteristic|series` собраны:

- `preparedStock` — готовый остаток из in-memory кэша (`/sync/stocks`);
- `calculatedStock` — результат расчёта по сырым данным;
- `difference = calculatedStock - preparedStock`;
- `isCalculationRoot`, `exclusionReason`, `calculation` — объяснение расчёта;
- `snapshots`, `compositions`, `movements` — сырые строки из SQLite для этого ключа.

Дополнительно возвращаются `snapshotDate` (максимальная дата загруженного среза), `preparedLastUpdate`, `total`, `limit`, `offset`. Если склад не указан, используется `StockCalculation:DefaultWarehouse`.

Типовой порядок разбора расхождения:

1. Взять `article` из `GET /api/internal/v1/stocks/difference`.
2. Открыть ту же позицию через `/api/internal/v1/diagnostics/stocks` и сравнить `snapshotDate` с датой, которую показывает 1С.
3. Проверить `snapshots`: `activeOnSite`, `onePackage`, `inStock`, резервы и `paidUnsecuredDemand`.
4. Проверить `compositions`: есть ли строка изделия в составе и корректно ли `quantityPerUnit`.
5. Проверить `movements`: не изменили ли дельты остаток после среза.
6. Для запроса к PostgreSQL 1С использовать тот же `snapshotDate`/период, что и в gateway.

## 6. Read-only запросы к PostgreSQL 1С

Gateway может выполнять только заранее описанные SELECT-запросы к БД 1С. Произвольный SQL через API запрещён.

### 6.1. Конфигурация

| Параметр | Переменная окружения | Назначение |
|---|---|---|
| `OneC:Enabled` | `OneC__Enabled` | Включить доступ к БД 1С |
| `ConnectionStrings:OneC` | `ConnectionStrings__OneC` | Строка подключения к PostgreSQL 1С; передавать только через секрет |
| `OneC:MetadataPath` | `OneC__MetadataPath` | Путь к JSON с описанием таблиц/полей/запросов (по умолчанию `onec-metadata.json` относительно ContentRoot) |
| `OneC:CommandTimeoutSeconds` | `OneC__CommandTimeoutSeconds` | Таймаут команды, 1..300 |
| `OneC:MaxRows` | `OneC__MaxRows` | Максимум строк на запрос, 1..5000 |

Строка подключения никогда не логируется. Файл метаданных можно монтировать в контейнер; он не содержит секретов.

### 6.2. Формат файла метаданных

```json
{
  "tables": {
    "snapshots": "public.v_gw_stock_snapshot",
    "compositions": "public.v_gw_product_composition",
    "movements": "public.v_gw_stock_movement"
  },
  "fields": {
    "snapshot": {
      "period": "period",
      "warehouse": "warehouse",
      "article": "article",
      "characteristic": "characteristic",
      "series": "series",
      "inStock": "in_stock",
      "reservedInWarehouse": "reserved_in_warehouse",
      "reservedForOrder": "reserved_for_order",
      "paidUnsecuredDemand": "paid_unsecured_demand"
    },
    "composition": {
      "productArticle": "product_article",
      "componentArticle": "component_article",
      "quantityPerUnit": "quantity_per_unit"
    }
  },
  "queries": {
    "stock_snapshot_at_date": {
      "description": "Срез остатков 1С на указанную дату",
      "sql": "SELECT {{fields.snapshot.article}} AS article, {{fields.snapshot.characteristic}} AS characteristic, {{fields.snapshot.series}} AS series, {{fields.snapshot.inStock}} AS in_stock, {{fields.snapshot.reservedInWarehouse}} AS reserved_in_warehouse, {{fields.snapshot.reservedForOrder}} AS reserved_for_order, {{fields.snapshot.paidUnsecuredDemand}} AS paid_unsecured_demand FROM {{tables.snapshots}} WHERE {{fields.snapshot.period}} = CAST(@period AS timestamp) AND ({{fields.snapshot.warehouse}} = @warehouse OR @warehouse IS NULL)",
      "parameters": ["period", "warehouse"],
      "requiredParameters": ["period"]
    },
    "composition_by_product": {
      "description": "Состав изделия на дату",
      "sql": "SELECT {{fields.composition.productArticle}} AS product_article, {{fields.composition.componentArticle}} AS component_article, {{fields.composition.quantityPerUnit}} AS quantity_per_unit FROM {{tables.compositions}} WHERE {{fields.composition.productArticle}} = @article",
      "parameters": ["article"],
      "requiredParameters": ["article"]
    }
  }
}
```

Правила:

- `tables` — логическое имя → физическая таблица или представление 1С.
- `fields` — логический тип → логическое поле → физическая колонка.
- `queries` — имя запроса → SQL и метаданные параметров.
- В SQL используются токены `{{tables.<Logical>}}` и `{{fields.<Type>.<Field>}}`; любые другие `{{...}}` приведут к ошибке конфигурации.
- Имена таблиц/колонок проверяются как идентификаторы; точки допустимы для `schema.table`.
- SQL должен быть одним `SELECT` или `WITH ... SELECT`; `;`, комментарии и ключевые слова `INSERT`, `UPDATE`, `DELETE`, `DROP`, `ALTER`, `CREATE`, `TRUNCATE`, `MERGE`, `GRANT`, `REVOKE`, `COPY`, `CALL`, `EXECUTE`, `VACUUM`, `DBLINK`, `PG_READ_FILE`, `PG_WRITE_FILE` запрещены.
- Параметры `@name` объявляются в `parameters`; обязательные — в `requiredParameters`. Значения передаются как текст, поэтому в SQL при необходимости используйте `CAST(@period AS timestamp)`, `CAST(@article AS text)` и т.п.
- Gateway сам добавляет `LIMIT @__limit OFFSET @__offset`; имена `__limit` и `__offset` зарезервированы.
- Если физические имена 1С содержат специальные символы, сделайте в 1С representations/view с простыми именами колонок и укажите их в метаданных.

### 6.3. Endpoint’ы

`GET /api/internal/v1/diagnostics/1c/queries` — список доступных запросов:

```json
{
  "configured": true,
  "data": [
    {
      "name": "stock_snapshot_at_date",
      "description": "Срез остатков 1С на указанную дату",
      "parameters": ["period", "warehouse"],
      "requiredParameters": ["period"]
    }
  ]
}
```

`GET /api/internal/v1/diagnostics/1c/query/{name}?period=...&warehouse=...&limit=100&offset=0` — выполнение whitelist-запроса:

```json
{
  "query": "stock_snapshot_at_date",
  "rows": [
    { "article": "PRD-001", "characteristic": "", "series": "", "in_stock": 10 }
  ],
  "count": 1,
  "limit": 100,
  "offset": 0
}
```

Ошибки: `400` — неизвестный запрос/параметр или нарушение whitelist; `503` — доступ к БД 1С не настроен или запрос к БД упал; `401` — неверный `X-Internal-Secret`.

## 7. Ошибки

- `400 Bad Request` — пустой массив, отсутствующий payload/model binding.
- `401 Unauthorized` — отсутствующий/неверный `X-Internal-Secret`.
- Ошибки формата: `{ "error": "...", "details": "..." }`.

## 8. Замечания по интеграции

- Передавать `warehouse` единообразно; рекомендуется явно: `Склад адресного хранения`.
- `article+characteristic+series` должны совпадать между срезом, движениями и составом.
- Для товаров без состава можно не передавать строки состава, но в срезе остатков обязательно нужно передать `activeOnSite: true` и `onePackage: true`; иначе gateway не учтёт такой товар в расчёте.
- Если на складе уходят несколько партий в одной номенклатуре, gateway суммирует/агрегирует по загруженным данным; предпочтительно передавать уже агрегированные значения по ключу.
- Регулярная загрузка готовых остатков в `/api/internal/v1/sync/stocks` не отключена по умолчанию для обратной совместимости.


