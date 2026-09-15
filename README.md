# Advert — рекламные сообщения для CS2

Плагин для [CounterStrikeSharp](https://docs.cssharp.dev/). Показывает рекламу PerfectTeam в чате по ротации и даёт команду `!kill`.

**Версия:** 1.3.0

## Как работает ротация

- Одно сообщение за раз (только если на сервере есть игроки)
- Интервал зависит от онлайна:
  - **1–5 игроков** — каждые **1.5 мин**
  - **6–15 игроков** — каждые **2 мин**
  - **16+ игроков** — каждые **2.5 мин**
- Первый показ через **~1.5 мин** после загрузки плагина
- Пустой сервер — сообщения не выводятся, очередь не сдвигается
- Полный цикл зависит от включённых сообщений в конфиге

| Сообщение | Ключ в конфиге | В цикле |
|-----------|----------------|---------|
| Полезные команды | `Commands` | 1× |
| Благодарность | `ThankYou` | 2× |
| Соцсети | `Socials` | 1× |
| Команды рангов | `RankCommands` | 1× |
| VIP — скины | `VipSkins` | 1× |
| VIP — кастомные раунды | `VipRounds` | 1× |
| Набор модераторов | `Moders` | 1× |

## Отключение рекламы

### Конфиг

`addons/counterstrikesharp/configs/plugins/Advert/Advert.json`

```json
{
  "Commands": true,
  "RankCommands": true,
  "Socials": true,
  "ThankYou": true,
  "VipSkins": true,
  "VipRounds": true,
  "Moders": true,
  "ConfigVersion": 1
}
```

Поставь `false` у ненужного типа — он выпадет из ротации.

### Меню для разработчиков

Команда: `!advertmenu` / `css_advertmenu`

Доступ **только** если SteamID есть в:

`addons/counterstrikesharp/configs/plugins/AdminPlugin/admins.json`

и у записи `immunity` **≥ 100**.

Обычным игрокам и модерам меню не открывается (без ответа в чат).

Изменения из меню сразу пишутся в `Advert.json`.

Перезагрузка конфига без меню:

```
css_advert_reload
```

(консоль сервера или разработчик с immunity ≥ 100)

## Команды

| Команда | Описание |
|---------|----------|
| `!advert` | Показать соцсети |
| `!rekl` | Показать благодарность |
| `!moders` | Показать набор модераторов |
| `!kill` | Убить себя |
| `!advertmenu` | Меню вкл/выкл рекламы (только разработчики) |
| `css_advert_reload` | Перезагрузить конфиг |

## Установка

1. Собрать проект или взять `Advert.dll` из `bin/Release/net8.0/`
2. Положить в `csgo/addons/counterstrikesharp/plugins/Advert/`
3. Перезапустить сервер или сделать `css_plugins load Advert`

## Сборка

```bash
dotnet build -c Release
```

Требуется .NET 8 и пакет `CounterStrikeSharp.API`.

## Автор

cody — [PerfectTeam](https://perfecteam.ru/)
