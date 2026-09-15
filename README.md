# Advert — рекламные сообщения для CS2

Плагин для [CounterStrikeSharp](https://docs.cssharp.dev/). Показывает рекламу PerfectTeam в чате по ротации и даёт команду `!kill`.

**Версия:** 1.5.1

## Меню (как AdminPlugin)

Тип UI из **MenuSelector** (`!menu`):

| Тип | Показ |
|-----|--------|
| HTML | центр-HUD, без мигания (chunk 20s / refresh 0.02s) |
| Chat | ChatMenu |
| WASD | W/S, E, R |

Пагинация как в AdminPlugin:

- **4 пункта** на страницу (`!1`–`!4`)
- `!7` — назад / в !menu
- `!8` — вперёд
- `!9` — закрыть

## Ротация

- Интервал от онлайна: 1.5 / 2 / 2.5 мин
- Первый показ ~1.5 мин после загрузки
- Типы сообщений включаются в `Advert.json` или через меню

## Конфиг

`addons/counterstrikesharp/configs/plugins/Advert/Advert.json`  
(поддерживаются комментарии `//` от CSS)

## Установка

1. На сервере должен быть **MenuSelector** (тот же, что для AdminPlugin / `!menu`)
2. `dotnet build -c Release`
3. `Advert.dll` → `plugins/Advert/`

## Автор

cody — [PerfectTeam](https://perfecteam.ru/)
