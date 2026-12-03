# Hardware compatibility

Blackout discovers capabilities at runtime. A device can expose lighting, read-only telemetry or speed control independently. The simulator and reference case model are available on any supported Windows PC.

| Feature | Implemented support |
| --- | --- |
| Direct lighting | Selected MSI GPU and ASUS Aura controllers, selected Corsair Commander Pro and Lighting Node controllers, and an allowlisted ADATA XPG ENE memory configuration. |
| LCD | MSI MPG CORELIQUID P22. Image, crop, rotation, brightness and off. |
| Windows lighting | Windows Dynamic Lighting devices that expose the LampArray interface. |
| OpenRGB | Optional localhost SDK connection for the v3 protocol. Exercised with a local protocol simulator. |
| GPU cooling | NVIDIA RPM readings where the driver exposes a tachometer. Speed control requires a writable channel and valid readings. |
| Board fans and pumps | ASUS PRIME Z790-A WIFI has been exercised on hardware. ROG STRIX Z790-E GAMING WIFI II and PRIME B650-PLUS have profiles that still need hardware validation. |

Physical validation includes the MSI P22 display, an MSI RTX 4070 Ti Gaming Slim, the ASUS PRIME Z790-A WIFI and the supported ADATA XPG memory configuration. Other direct controller paths have protocol coverage that varies by device. Inspect the detected capabilities before applying a scene.

Some motherboard and memory operations use the official [PawnIO driver](https://pawnio.eu/). `Fans → Access` exposes the optional cooling permission for drivers that require it. Blackout's cooling controller works during the session and requests restoration of firmware control when it disconnects. To release managed channels manually, choose **Restore all to auto**.

## Совместимость

Поддержка определяется отдельно для подсветки, чтения показаний и регулировки оборотов. Виртуальный стенд и типовая модель корпуса доступны на любом совместимом ПК с Windows.

| Возможность | Реализация |
| --- | --- |
| Прямая подсветка | Некоторые контроллеры MSI и ASUS Aura, Corsair Commander Pro и Lighting Node, а также проверенная конфигурация памяти ADATA XPG с контроллером ENE. |
| Экран | MSI MPG CORELIQUID P22. Изображение, кадрирование, поворот, яркость и выключение. |
| Подсветка Windows | Устройства Dynamic Lighting, которые предоставляют интерфейс LampArray. |
| OpenRGB | Необязательное локальное подключение по протоколу SDK v3. Проверено на имитаторе протокола. |
| Видеокарты | Обороты NVIDIA при доступном тахометре. Регулировка требует разрешённой записи и достоверных показаний. |
| Платы и помпы | ASUS PRIME Z790-A WIFI проверена на железе. Профили ROG STRIX Z790-E GAMING WIFI II и PRIME B650-PLUS требуют физической проверки. |

На железе также проверены MSI P22, MSI RTX 4070 Ti Gaming Slim и поддерживаемая конфигурация ADATA XPG. Возможности каждого устройства можно посмотреть в Blackout до передачи сцены.

Для некоторых операций с платой и памятью нужен официальный [драйвер PawnIO](https://pawnio.eu/). Разрешение на регулировку доступно в **Вентиляторы → Доступ**. Кривые действуют в сеансе. При разрыве связи Blackout запрашивает возврат управления драйверу. Для ручного возврата предназначена команда **Все в авто**.
