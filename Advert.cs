using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

namespace AdvertPlugin;

public class AdvertPlugin : BasePlugin, IPluginConfig<AdvertConfig>
{
    public override string ModuleName => "Advert";
    public override string ModuleAuthor => "cody";
    public override string ModuleVersion => "1.3.0";

    public AdvertConfig Config { get; set; } = new();

    private const int LowOnlineThreshold = 5;
    private const int MediumOnlineThreshold = 15;

    /// <summary>Первый показ после загрузки (сек). Фиксированный — в Load() игровые API ещё недоступны.</summary>
    private const float StartupDelay = 90.0f;

    /// <summary>Интервал между сообщениями при малом онлайне (1–5 игроков).</summary>
    private const float IntervalLowOnline = 90.0f;

    /// <summary>Интервал при среднем онлайне (6–15 игроков).</summary>
    private const float IntervalMediumOnline = 120.0f;

    /// <summary>Интервал при большом онлайне (16+ игроков).</summary>
    private const float IntervalHighOnline = 150.0f;

    private CounterStrikeSharp.API.Modules.Timers.Timer? _startupTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _rotationTimer;
    private Action[] _rotation = [];
    private int _messageIndex;

    public void OnConfigParsed(AdvertConfig config)
    {
        Config = config;
        RebuildRotation();
        Console.WriteLine($"[AdvertPlugin] Конфиг загружен. Активных сообщений в ротации: {_rotation.Length}");
    }

    public override void Load(bool hotReload)
    {
        AddCommand("css_advert", "Показать рекламу соцсетей", OnAdvertCommand);
        AddCommand("css_rekl", "Показать благодарность игрокам", OnThankCommand);
        AddCommand("css_moders", "Объявить о наборе модераторов", OnModersCommand);
        AddCommand("css_kill", "Убить себя", OnKillCommand);
        AddCommand("css_advert_reload", "Перезагрузить конфиг рекламы", OnReloadConfigCommand);
        AddCommand("css_advertmenu", "Меню управления рекламой (только разработчики)", OnAdvertMenuCommand);

        RebuildRotation();
        _messageIndex = 0;

        _startupTimer = AddTimer(StartupDelay, () =>
        {
            ShowNextMessage();
            ScheduleNextMessage();
        });

        Console.WriteLine("[AdvertPlugin] Ротация сообщений запущена (интервал зависит от онлайна: 1.5–2.5 мин).");
    }

    public override void Unload(bool hotReload)
    {
        _startupTimer?.Kill();
        _rotationTimer?.Kill();
        _startupTimer = null;
        _rotationTimer = null;
    }

    private string GetConfigFilePath()
    {
        return Path.Combine(
            Server.GameDirectory,
            "csgo",
            "addons",
            "counterstrikesharp",
            "configs",
            "plugins",
            "Advert",
            "Advert.json");
    }

    private void RebuildRotation()
    {
        var list = new List<Action>();

        if (Config.Commands)
            list.Add(ShowCommandsChatMessage);

        if (Config.ThankYou)
            list.Add(ShowThankYouMessage);

        if (Config.Socials)
            list.Add(ShowAdvertMessage);

        if (Config.RankCommands)
            list.Add(ShowRankCommandsChatMessage);

        if (Config.VipSkins)
            list.Add(ShowVipSkinsMessage);

        if (Config.ThankYou)
            list.Add(ShowThankYouMessage);

        if (Config.VipRounds)
            list.Add(ShowVipRoundMessage);

        if (Config.Moders)
            list.Add(ShowModerMessage);

        _rotation = list.ToArray();
        if (_rotation.Length > 0)
            _messageIndex %= _rotation.Length;
        else
            _messageIndex = 0;
    }

    private void SaveConfigToDisk()
    {
        var path = GetConfigFilePath();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    private bool TryReloadConfigFromDisk(out string error)
    {
        error = string.Empty;
        var path = GetConfigFilePath();
        if (!File.Exists(path))
        {
            error = $"Конфиг не найден: {path}";
            return false;
        }

        try
        {
            var json = File.ReadAllText(path);
            var config = JsonSerializer.Deserialize<AdvertConfig>(json);
            if (config == null)
            {
                error = "Не удалось разобрать конфиг.";
                return false;
            }

            OnConfigParsed(config);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static int GetOnlinePlayers()
    {
        try
        {
            return Utilities.GetPlayers().Count(p => p is { IsValid: true, IsBot: false });
        }
        catch (NativeException)
        {
            return 0;
        }
    }

    private static float GetMessageInterval()
    {
        var online = GetOnlinePlayers();
        if (online <= LowOnlineThreshold)
            return IntervalLowOnline;
        if (online <= MediumOnlineThreshold)
            return IntervalMediumOnline;
        return IntervalHighOnline;
    }

    private void ScheduleNextMessage()
    {
        _rotationTimer?.Kill();
        _rotationTimer = AddTimer(GetMessageInterval(), () =>
        {
            ShowNextMessage();
            ScheduleNextMessage();
        });
    }

    private void ShowNextMessage()
    {
        if (_rotation.Length == 0 || GetOnlinePlayers() == 0)
            return;

        _rotation[_messageIndex]();
        _messageIndex = (_messageIndex + 1) % _rotation.Length;
    }

    private void OpenAdvertDevMenu(CCSPlayerController player)
    {
        var menu = new CenterHtmlMenu($"Advert · активных: {_rotation.Length}", this)
        {
            PostSelectAction = PostSelectAction.Close
        };

        AddToggleOption(menu, "Полезные команды", () => Config.Commands, v => Config.Commands = v);
        AddToggleOption(menu, "Команды рангов", () => Config.RankCommands, v => Config.RankCommands = v);
        AddToggleOption(menu, "Соцсети", () => Config.Socials, v => Config.Socials = v);
        AddToggleOption(menu, "Благодарность", () => Config.ThankYou, v => Config.ThankYou = v);
        AddToggleOption(menu, "VIP — скины", () => Config.VipSkins, v => Config.VipSkins = v);
        AddToggleOption(menu, "VIP — раунды", () => Config.VipRounds, v => Config.VipRounds = v);
        AddToggleOption(menu, "Набор модераторов", () => Config.Moders, v => Config.Moders = v);

        menu.AddMenuOption("Перезагрузить из файла", (p, _) =>
        {
            if (!DeveloperAccess.IsDeveloper(p))
                return;

            if (TryReloadConfigFromDisk(out var error))
            {
                p.PrintToChat($" {ChatColors.Green}[Advert]{ChatColors.Default} Конфиг перезагружен. Активных: {_rotation.Length}");
            }
            else
            {
                p.PrintToChat($" {ChatColors.Red}[Advert]{ChatColors.Default} Ошибка: {error}");
            }

            OpenAdvertDevMenu(p);
        });

        MenuManager.OpenCenterHtmlMenu(this, player, menu);
    }

    private void AddToggleOption(
        CenterHtmlMenu menu,
        string title,
        Func<bool> getter,
        Action<bool> setter)
    {
        var enabled = getter();
        var mark = enabled ? "ON" : "OFF";
        menu.AddMenuOption($"[{mark}] {title}", (player, _) =>
        {
            if (!DeveloperAccess.IsDeveloper(player))
            {
                player.PrintToChat($" {ChatColors.Red}[Advert]{ChatColors.Default} Нет доступа.");
                return;
            }

            var next = !getter();
            setter(next);
            RebuildRotation();
            SaveConfigToDisk();

            var state = next ? "включено" : "выключено";
            player.PrintToChat($" {ChatColors.Green}[Advert]{ChatColors.Default} {title}: {state}");
            OpenAdvertDevMenu(player);
        });
    }

    private static void PrintBanner(string title)
    {
        Server.PrintToChatAll($" {ChatColors.Gold}━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Orange}⚡ {ChatColors.Gold}PerfectTeam {ChatColors.Orange}⚡ {ChatColors.Grey}│ {ChatColors.LightBlue}{title}{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Gold}━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━{ChatColors.Default}");
    }

    private static void PrintFooter()
    {
        Server.PrintToChatAll($" {ChatColors.Gold}━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━{ChatColors.Default}");
    }

    private void ShowCommandsChatMessage()
    {
        PrintBanner("Полезные команды");
        Server.PrintToChatAll($" {ChatColors.Green}!ws {ChatColors.Grey}— выбор скинов оружия{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!vip {ChatColors.Grey}— меню привилегий{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!kill !suicide {ChatColors.Grey}— самоубийство{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!rs {ChatColors.Grey}— сброс личного счёта {ChatColors.Default}");
        PrintFooter();
    }

    private void ShowRankCommandsChatMessage()
    {
        PrintBanner("Команды рангов");
        Server.PrintToChatAll($" {ChatColors.Green}!rank {ChatColors.Grey}— статистика в чате{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!lvl {ChatColors.Grey}— меню рангов{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!session {ChatColors.Grey}— меню сессии{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!top {ChatColors.Grey}— топ по опыту{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!toptime {ChatColors.Grey}— топ по времени{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowAdvertMessage()
    {
        PrintBanner("Наши соцсети");
        Server.PrintToChatAll($" {ChatColors.Purple}Discord {ChatColors.Grey}→ {ChatColors.Green}discord.gg/urzEBMnPpy{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.LightBlue}Telegram {ChatColors.Grey}→ {ChatColors.Green}t.me/PerfectTeamCS2{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Yellow}Сайт {ChatColors.Grey}→ {ChatColors.Green}perfecteam.ru{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowThankYouMessage()
    {
        PrintBanner("Спасибо за выбор проекта!");
        Server.PrintToChatAll($" {ChatColors.Default}Спасибо что выбрали проект {ChatColors.Gold}PerfectTeam{ChatColors.Default}!");
        Server.PrintToChatAll($" {ChatColors.Grey}Приятной игры и хорошего настроения!{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowModerMessage()
    {
        PrintBanner("Набор модераторов");
        Server.PrintToChatAll($" {ChatColors.Default}Ищем {ChatColors.Gold}активных{ChatColors.Default} игроков, знающих правила");
        Server.PrintToChatAll($" {ChatColors.Default}и готовых помогать следить за порядком на серверах.");
        Server.PrintToChatAll($" {ChatColors.Yellow}Заявка {ChatColors.Grey}→ {ChatColors.Green}perfecteam.ru/my-request{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowVipRoundMessage()
    {
        PrintBanner("VIP — Кастомные раунды");
        Server.PrintToChatAll($" {ChatColors.Default}Привилегия {ChatColors.Green}Plus {ChatColors.Default}открывает доступ к кастомным раундам.");
        Server.PrintToChatAll($" {ChatColors.Yellow}Команда {ChatColors.Grey}→ {ChatColors.Green}!round{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Yellow}Подробнее {ChatColors.Grey}→ {ChatColors.Green}perfecteam.ru{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowVipSkinsMessage()
    {
        PrintBanner("VIP — Скины оружия");
        Server.PrintToChatAll($" {ChatColors.Default}Скины без ограничений доступны с привилегии {ChatColors.Blue}Standart{ChatColors.Default}.");
        Server.PrintToChatAll($" {ChatColors.Default}Статус от {ChatColors.Red}35 ₽{ChatColors.Default} — команда {ChatColors.Green}!ws{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Yellow}Магазин {ChatColors.Grey}→ {ChatColors.Green}perfecteam.ru/shop{ChatColors.Default}");
        PrintFooter();
    }

    private void OnKillCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player is not { IsValid: true } || !player.PawnIsAlive)
            return;

        player.CommitSuicide(explode: false, force: true);
    }

    private void OnAdvertCommand(CCSPlayerController? player, CommandInfo command)
    {
        ShowAdvertMessage();
    }

    private void OnThankCommand(CCSPlayerController? player, CommandInfo command)
    {
        ShowThankYouMessage();
    }

    private void OnModersCommand(CCSPlayerController? player, CommandInfo command)
    {
        ShowModerMessage();
    }

    private void OnAdvertMenuCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player is not { IsValid: true })
        {
            Console.WriteLine("[AdvertPlugin] Меню доступно только игроку в игре. Из консоли используйте css_advert_reload.");
            return;
        }

        if (!DeveloperAccess.IsDeveloper(player))
        {
            // Без подсказок обычным игрокам/модерам.
            return;
        }

        OpenAdvertDevMenu(player);
    }

    private void OnReloadConfigCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null)
        {
            if (!DeveloperAccess.IsDeveloper(player))
                return;

            if (TryReloadConfigFromDisk(out var playerError))
                command.ReplyToCommand($"[Advert] Конфиг перезагружен. Активных сообщений: {_rotation.Length}");
            else
                command.ReplyToCommand($"[Advert] Ошибка: {playerError}");
            return;
        }

        if (TryReloadConfigFromDisk(out var error))
            Console.WriteLine($"[AdvertPlugin] Конфиг перезагружен. Активных сообщений: {_rotation.Length}");
        else
            Console.WriteLine($"[AdvertPlugin] {error}");
    }
}
