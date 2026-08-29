using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

namespace AdvertPlugin;

public class AdvertPlugin : BasePlugin
{
    public override string ModuleName => "Advert";
    public override string ModuleAuthor => "cody";
    public override string ModuleVersion => "1.1.2";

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
    private int _messageIndex;

    // Вся ротация — только в чат.
    private Action[] CreateRotation() =>
    [
        ShowCommandsChatMessage,
        ShowThankYouMessage,
        ShowAdvertMessage,
        ShowRankCommandsChatMessage,
        ShowVipSkinsMessage,
        ShowThankYouMessage,
        ShowVipRoundMessage,
        ShowModerMessage
    ];

    public override void Load(bool hotReload)
    {
        AddCommand("css_advert", "Показать рекламу соцсетей", OnAdvertCommand);
        AddCommand("css_rekl", "Показать благодарность игрокам", OnThankCommand);
        AddCommand("css_moders", "Объявить о наборе модераторов", OnModersCommand);
        AddCommand("css_kill", "Убить себя", OnKillCommand);

        var rotation = CreateRotation();
        _messageIndex = 0;

        _startupTimer = AddTimer(StartupDelay, () =>
        {
            ShowNextMessage(rotation);
            ScheduleNextMessage(rotation);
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

    private void ScheduleNextMessage(Action[] rotation)
    {
        _rotationTimer?.Kill();
        _rotationTimer = AddTimer(GetMessageInterval(), () =>
        {
            ShowNextMessage(rotation);
            ScheduleNextMessage(rotation);
        });
    }

    private void ShowNextMessage(Action[] rotation)
    {
        if (GetOnlinePlayers() == 0)
            return;

        rotation[_messageIndex]();
        _messageIndex = (_messageIndex + 1) % rotation.Length;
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
}
