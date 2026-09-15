using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using System.Reflection;

namespace AdvertPlugin;

/// <summary>
/// Пытается встроить пункт Advert в общий !menu AdminPlugin / SimpleAdmin.
/// </summary>
internal sealed class AdminMenuBridge
{
    private readonly AdvertPlugin _plugin;
    private bool _registered;

    public AdminMenuBridge(AdvertPlugin plugin)
    {
        _plugin = plugin;
    }

    public void TryRegister()
    {
        if (_registered)
            return;

        // Advert отдаёт свой API — AdminPlugin может открыть меню через capability.
        try
        {
            Capabilities.RegisterPluginCapability(
                new PluginCapability<IAdvertMenuApi>("advert:menu"),
                () => _plugin);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AdvertPlugin] advert:menu capability: {ex.Message}");
        }

        if (TryRegisterViaCapability("adminplugin:api") ||
            TryRegisterViaCapability("admin:api") ||
            TryRegisterViaCapability("adminmenu:api") ||
            TryRegisterViaCapability("adminplugin:menu") ||
            TryRegisterViaSimpleAdmin())
        {
            _registered = true;
            Console.WriteLine("[AdvertPlugin] Пункт Advert зарегистрирован в общем меню.");
            return;
        }

        Console.WriteLine("[AdvertPlugin] Авто-регистрация в !menu не найдена. Добавь в AdminPlugin пункт с командой css_advert.");
    }

    private bool TryRegisterViaSimpleAdmin()
    {
        try
        {
            var cap = new PluginCapability<object>("simpleadmin:api");
            var api = cap.Get();
            if (api == null)
                return false;

            var type = api.GetType();

            // RegisterMenuCategory(categoryId, name, permission?)
            var cat = type.GetMethods().FirstOrDefault(m =>
                m.Name == "RegisterMenuCategory" && m.GetParameters().Length is >= 2 and <= 3);
            cat?.Invoke(api, cat.GetParameters().Length == 2
                ? ["advert", "Advert"]
                : ["advert", "Advert", "@css/root"]);

            // RegisterMenu(categoryId, menuId, menuName, factory, permission?, command?)
            var register = type.GetMethods().FirstOrDefault(m =>
            {
                if (m.Name != "RegisterMenu")
                    return false;
                var p = m.GetParameters();
                return p.Length >= 4 && p[3].ParameterType.IsSubclassOf(typeof(Delegate));
            });

            if (register == null)
                return false;

            var factoryParam = register.GetParameters()[3].ParameterType;
            var factory = CreateFactoryDelegate(factoryParam);
            if (factory == null)
                return false;

            var args = new List<object?> { "advert", "advert_settings", "Advert settings", factory };
            var parameters = register.GetParameters();
            if (parameters.Length >= 5)
                args.Add("@css/root");
            if (parameters.Length >= 6)
                args.Add("css_advert");
            while (args.Count < parameters.Length)
                args.Add(parameters[args.Count].HasDefaultValue ? parameters[args.Count].DefaultValue : null);

            register.Invoke(api, args.ToArray());
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AdvertPlugin] SimpleAdmin register: {ex.Message}");
            return false;
        }
    }

    private bool TryRegisterViaCapability(string capabilityName)
    {
        try
        {
            var cap = new PluginCapability<object>(capabilityName);
            var api = cap.Get();
            if (api == null)
                return false;

            var type = api.GetType();

            // Варианты: AddMenuOption / RegisterMenuOption / AddToMainMenu / RegisterCommand
            foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                if (method.Name is not ("AddMenuOption" or "RegisterMenuOption" or "AddToMainMenu"
                    or "RegisterMainMenuOption" or "AddMenuItem" or "RegisterMenu"))
                    continue;

                var parameters = method.GetParameters();
                if (parameters.Length < 2)
                    continue;

                if (TryInvokeRegister(method, api, parameters))
                    return true;
            }
        }
        catch
        {
            // capability отсутствует — нормально
        }

        return false;
    }

    private bool TryInvokeRegister(MethodInfo method, object api, ParameterInfo[] parameters)
    {
        try
        {
            var args = new object?[parameters.Length];

            for (var i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                var name = p.Name?.ToLowerInvariant() ?? string.Empty;
                var pt = p.ParameterType;

                if (pt == typeof(string))
                {
                    if (name.Contains("command") || name.Contains("cmd"))
                        args[i] = "css_advert";
                    else if (name.Contains("id"))
                        args[i] = "advert";
                    else if (name.Contains("perm") || name.Contains("flag"))
                        args[i] = "@css/root";
                    else if (name.Contains("categor"))
                        args[i] = "server";
                    else
                        args[i] = "Advert";
                }
                else if (pt == typeof(int) || pt == typeof(uint))
                {
                    args[i] = DeveloperAccess.RequiredImmunity;
                }
                else if (pt == typeof(bool))
                {
                    args[i] = true;
                }
                else if (pt.IsSubclassOf(typeof(Delegate)) || typeof(Delegate).IsAssignableFrom(pt))
                {
                    args[i] = CreateActionDelegate(pt);
                }
                else if (p.HasDefaultValue)
                {
                    args[i] = p.DefaultValue;
                }
                else
                {
                    args[i] = null;
                }
            }

            method.Invoke(api, args);
            Console.WriteLine($"[AdvertPlugin] !menu: вызван {api.GetType().Name}.{method.Name}");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AdvertPlugin] !menu register {method.Name}: {ex.InnerException?.Message ?? ex.Message}");
            return false;
        }
    }

    private Delegate? CreateFactoryDelegate(Type delegateType)
    {
        try
        {
            // Func<CCSPlayerController, object> или Func<CCSPlayerController, ?, object>
            var invoke = delegateType.GetMethod("Invoke");
            if (invoke == null)
                return null;

            var parameters = invoke.GetParameters();
            if (parameters.Length == 1 && parameters[0].ParameterType == typeof(CCSPlayerController))
            {
                Func<CCSPlayerController, object> factory = player =>
                {
                    _plugin.OpenAdvertDevMenuPublic(player, fromMainMenu: true);
                    return null!;
                };
                return factory;
            }

            if (parameters.Length == 2 && parameters[0].ParameterType == typeof(CCSPlayerController))
            {
                // Func<CCSPlayerController, MenuContext, object>
                var method = typeof(AdminMenuBridge).GetMethod(
                    nameof(FactoryWithContext),
                    BindingFlags.Instance | BindingFlags.NonPublic);
                return Delegate.CreateDelegate(delegateType, this, method!);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AdvertPlugin] factory delegate: {ex.Message}");
        }

        return null;
    }

    private object? FactoryWithContext(CCSPlayerController player, object? context)
    {
        _plugin.OpenAdvertDevMenuPublic(player, fromMainMenu: true);
        return null;
    }

    private Delegate? CreateActionDelegate(Type delegateType)
    {
        try
        {
            var invoke = delegateType.GetMethod("Invoke");
            if (invoke == null)
                return null;

            var parameters = invoke.GetParameters();
            if (parameters.Length == 0)
            {
                return (Action)(() => { });
            }

            if (parameters.Length == 1 && parameters[0].ParameterType == typeof(CCSPlayerController))
            {
                Action<CCSPlayerController> action = player =>
                    _plugin.OpenAdvertDevMenuPublic(player, fromMainMenu: true);
                return action;
            }

            if (parameters.Length == 1)
            {
                // Action<object> — возможно menu builder
                return Delegate.CreateDelegate(
                    delegateType,
                    this,
                    typeof(AdminMenuBridge).GetMethod(nameof(OpenFromObject), BindingFlags.Instance | BindingFlags.NonPublic)!);
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    private void OpenFromObject(object? playerObj)
    {
        if (playerObj is CCSPlayerController player)
            _plugin.OpenAdvertDevMenuPublic(player, fromMainMenu: true);
    }
}

/// <summary>Публичный API для AdminPlugin / других меню.</summary>
public interface IAdvertMenuApi
{
    void OpenAdvertMenu(CCSPlayerController player);
}
