using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.Events;

namespace MakeItFoundInRaid;

[BepInPlugin(Guid, "Make it found in raid", "4.1.6")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string Guid = "com.dezek.makeitfoundinraid.client";
    private const string Caption = "Make it found in raid";
    private const string Route = "/makeitfoundinraid/mark";
    private static ManualLogSource Log;
    private static Harmony harmony;
    private static Type itemType, containerType, worldType;
    private static object selectedItem;
    private static string selectedView;
    private static int menuDepth;
    private static readonly HashSet<string> Busy = new HashSet<string>();
    private static readonly BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly Dictionary<string, Type> Types = new Dictionary<string, Type>();
    private static readonly Dictionary<(Type, string), (PropertyInfo Property, FieldInfo Field)> Members = new Dictionary<(Type, string), (PropertyInfo, FieldInfo)>();

    private void Awake()
    {
        Log = Logger;
        try
        {
            var context = AccessTools.TypeByName("EFT.UI.ItemUiContext");
            itemType = AccessTools.TypeByName("EFT.InventoryLogic.Item");
            containerType = AccessTools.TypeByName("EFT.UI.InteractionButtonsContainer") ?? AccessTools.TypeByName("InteractionButtonsContainer");
            worldType = AccessTools.TypeByName("EFT.GameWorld");
            if (context == null || itemType == null || containerType == null || worldType == null)
                throw new MissingMemberException("Required Tarkov UI types were not found.");
            // Look this up at startup so the first context menu doesn't stall.
            FindType("SuccessfulResult");
            harmony = new Harmony(Guid);
            var show = context.GetMethods(Flags).Where(m => m.Name == "ShowContextMenu").ToArray();
            var get = context.GetMethods(Flags).Where(m => m.Name == "GetItemContextInteractions").ToArray();
            if (show.Length == 0 || get.Length == 0) throw new MissingMethodException("Inventory menu methods not found.");
            foreach (var m in get)
                harmony.Patch(m, prefix: Patch(nameof(CaptureItem)));
            foreach (var m in show)
                harmony.Patch(m, prefix: Patch(nameof(BeginMenu)), postfix: Patch(nameof(EndMenu)), finalizer: Patch(nameof(FinishMenu)));
            Log.LogInfo("Make it found in raid loaded (stash/PMC inventory only).");
        }
        catch (Exception e)
        {
            harmony?.UnpatchSelf();
            Log.LogError("Could not install inventory patches: " + e);
        }
    }

    private static HarmonyMethod Patch(string name) => new HarmonyMethod(typeof(Plugin).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));

    private static void BeginMenu(object[] __args)
    {
        if (menuDepth++ == 0) { selectedItem = null; selectedView = null; }
        CaptureItem(__args);
    }

    private static void CaptureItem(object[] __args)
    {
        if (menuDepth == 0 || __args == null) return;
        foreach (var arg in __args)
        {
            if (arg == null) continue;
            var item = itemType.IsInstanceOfType(arg) ? arg : Read(arg, "Item");
            if (item != null && itemType.IsInstanceOfType(item))
            {
                selectedItem = item;
                selectedView = Read(arg, "ViewType")?.ToString() ?? selectedView;
                return;
            }
        }
    }

    private static Exception FinishMenu(Exception __exception)
    {
        menuDepth = Math.Max(0, menuDepth - 1);
        if (menuDepth == 0) { selectedItem = null; selectedView = null; }
        return __exception;
    }

    private static bool InRaid() => UnityEngine.Object.FindObjectOfType(worldType) != null;

    private static void EndMenu(object __instance)
    {
        try
        {
            if (menuDepth != 1 || selectedItem == null || InRaid()) return;
            if (selectedView != null && new[] {"Trader", "Ragfair", "Handbook", "Flea", "Mail", "Offer", "Quest", "Modding", "Preset"}
                .Any(s => selectedView.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)) return;
            var item = selectedItem;
            var id = Read(item, "Id")?.ToString();
            if (!ValidId(id)) return;
            var menu = Read(__instance, "ContextMenu");
            var transform = Read(menu, "Transform") as Transform ?? (menu as Component)?.transform;
            if (transform == null) throw new MissingMemberException("ContextMenu.Transform");
            var container = transform.GetComponentsInChildren(containerType, true)
                .OfType<Component>().FirstOrDefault(c => c.gameObject.activeInHierarchy);
            if (container == null) throw new MissingMemberException("Active InteractionButtonsContainer");
            AddNativeButton(container, item, id);
        }
        catch (Exception e) { Log.LogWarning("FIR context menu unavailable: " + e); }
    }

    private static void AddNativeButton(Component container, object item, string id)
    {
        var template = Read(container, "_buttonTemplate");
        var parent = Read(container, "_buttonsContainer") as RectTransform;
        if (template == null || parent == null) throw new MissingMemberException("Context menu button template/container");
        var methods = container.GetType().GetMethods(Flags);
        // Match the native factory by signature, so renamed method_1 is not required.
        var factory = methods.SingleOrDefault(m => {
            var p = m.GetParameters();
            return p.Length == 9 && p[0].ParameterType == typeof(string) && p[1].ParameterType == typeof(string)
                && p[2].ParameterType.IsInstanceOfType(template) && p[3].ParameterType.IsInstanceOfType(parent)
                && p[4].ParameterType == typeof(Sprite) && p[5].ParameterType == typeof(Action)
                && p[6].ParameterType == typeof(Action) && p[7].ParameterType == typeof(bool) && p[8].ParameterType == typeof(bool)
                && p[2].ParameterType.IsAssignableFrom(m.ReturnType);
        });
        if (factory == null) throw new MissingMethodException("Native context menu button factory");
        var buttonType = factory.ReturnType;
        var addCandidates = methods.Where(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == buttonType).ToArray();
        var add = addCandidates.FirstOrDefault(m => m.Name == "AddButton" || m.Name == "method_5" || m.Name == "RegisterButton")
            ?? (addCandidates.Length == 1 ? addCandidates[0] : null);
        if (add == null) throw new MissingMethodException("Native context menu button registration");
        // The native button factory creates the same control used by regular item menu entries.
        // Both the native action and the Unity click fallback can fire on the same click.
        // A per-menu guard makes this one request, even if both listeners run.
        bool dispatched = false;
        Action click = () => {
            if (dispatched) return;
            dispatched = true;
            Log.LogInfo("[FIR] Click received for item " + id);
            Mark(item, id);
        };
        Action hover = () => { };
        var button = factory.Invoke(container, new object[] { Guid, Caption, template, parent, null, click, hover, false, true });
        if (button == null) throw new InvalidOperationException("Button factory returned null.");
        try
        {
            var set = button.GetType().GetMethods(Flags).FirstOrDefault(m => m.Name == "SetButtonInteraction" && m.GetParameters().Length == 1);
            if (set != null)
            {
                var successType = FindType("SuccessfulResult");
                var success = successType == null ? null : ReadStatic(successType, "New");
                if (success != null && set.GetParameters()[0].ParameterType.IsInstanceOfType(success)) set.Invoke(button, new[] { success });
            }
            add.Invoke(container, new[] { button });
            if (button is Component control)
            {
                var unityButton = control.GetComponent<Button>() ?? control.GetComponentInChildren<Button>(true);
                if (unityButton != null)
                {
                    unityButton.interactable = true;
                    var binding = unityButton.GetComponent<FirButtonBinding>() ?? unityButton.gameObject.AddComponent<FirButtonBinding>();
                    if (binding.Listener != null) unityButton.onClick.RemoveListener(binding.Listener);
                    binding.Listener = () => click();
                    unityButton.onClick.AddListener(binding.Listener);
                    Log.LogDebug("[FIR] Unity button click fallback bound.");
                }
                else
                {
                    var relay = control.GetComponent<FirClickRelay>() ?? control.gameObject.AddComponent<FirClickRelay>();
                    relay.Click = click;
                    Log.LogDebug("[FIR] Pointer click fallback bound.");
                }
            }
        }
        catch
        {
            if (button is Component component) UnityEngine.Object.Destroy(component.gameObject);
            throw;
        }
    }

    private static async void Mark(object item, string id)
    {
        if (!Busy.Add(id)) return;
        try
        {
            if (InRaid()) { Log.LogWarning("[FIR] Ignored: game world active."); return; }
            var request = FindType("SPT.Common.Http.RequestHandler");
            if (request == null) throw new MissingMemberException("SPT RequestHandler");
            var hostLocal = ReadStatic(request, "IsLocal");
            if (!(hostLocal is bool local) || !local) throw new InvalidOperationException("Only a local SPT server is supported.");
            var post = request.GetMethod("PostJsonAsync", BindingFlags.Public | BindingFlags.Static, null, new[] {typeof(string), typeof(string)}, null);
            if (post == null) throw new MissingMethodException("RequestHandler.PostJsonAsync");
            Log.LogInfo("[FIR] Sending mark request for " + id);
            var task = (Task<string>)post.Invoke(null, new object[] {Route, "{\"itemId\":\"" + id + "\"}"});
            var result = await task;
            Log.LogInfo("[FIR] Server response: " + result);
            if (result == null || !Regex.IsMatch(result, "\"marked\"\\s*:\\s*true", RegexOptions.IgnoreCase))
            {
                Log.LogWarning("Server did not mark item " + id + ": " + result);
                return;
            }
            if (TrySetFir(item))
            {
                TryRefresh(item);
                Log.LogInfo("[FIR] Marked as Found in Raid: " + id + "; current SpawnedInSession=" + Read(item, "SpawnedInSession") + "; MarkedAsSpawnedInSession=" + Read(item, "MarkedAsSpawnedInSession"));
            }
            else Log.LogWarning("Item marked and saved on server; local FIR setter not found. Restart SPT to see it: " + id);
        }
        catch (Exception e) { Log.LogError("Could not mark item as Found in Raid: " + e); }
        finally { Busy.Remove(id); }
    }

    private static bool ValidId(string id) => id != null && Regex.IsMatch(id, "^[a-fA-F0-9]{24}$");

    private static bool IsTrue(object item, string name)
    {
        try { return Read(item, name) is bool value && value; }
        catch { return false; }
    }

    private static bool TrySetFir(object item)
    {
        // Prefer the actual stored flag, not a derived "all parts are FIR" property.
        foreach (string name in new[] { "SpawnedInSession", "MarkedAsSpawnedInSession", "FoundInRaid" })
        {
            try
            {
                var prop = AccessTools.Property(item.GetType(), name);
                if (prop != null && (prop.PropertyType == typeof(bool) || prop.PropertyType == typeof(bool?)) && prop.GetSetMethod(true) != null)
                {
                    prop.SetValue(item, true);
                    if (IsTrue(item, name)) { Log.LogInfo("[FIR] Local property set: " + name); return true; }
                }
                var field = AccessTools.Field(item.GetType(), name);
                if (field != null && (field.FieldType == typeof(bool) || field.FieldType == typeof(bool?)) && !field.IsInitOnly)
                {
                    field.SetValue(item, true);
                    if (IsTrue(item, name)) { Log.LogInfo("[FIR] Local field set: " + name); return true; }
                }
            }
            catch (Exception e) { Log.LogWarning("[FIR] Local setter " + name + ": " + e.Message); }
        }
        foreach (string name in new[] { "SetSpawnedInSession", "SetMarkedAsSpawnedInSession", "SetFoundInRaid" })
        {
            try
            {
                var method = AccessTools.Method(item.GetType(), name, new[] { typeof(bool) });
                if (method != null)
                {
                    method.Invoke(item, new object[] { true });
                    if (IsTrue(item, "SpawnedInSession") || IsTrue(item, "MarkedAsSpawnedInSession") || IsTrue(item, "FoundInRaid"))
                    { Log.LogInfo("[FIR] Local method used: " + name); return true; }
                }
            }
            catch (Exception e) { Log.LogWarning("[FIR] Local method " + name + ": " + e.Message); }
        }
        // Record only metadata, not profile contents or credentials, for diagnosis.
        for (Type t = item.GetType(); t != null; t = t.BaseType)
        {
            var members = t.GetMembers(Flags | BindingFlags.DeclaredOnly)
                .Where(m => Regex.IsMatch(m.Name, "spawn|raid|refresh|change|update", RegexOptions.IgnoreCase));
            Log.LogInfo("[FIR] Candidate members of " + t.FullName + ": " + string.Join("; ", members.Select(m => m.ToString())));
        }
        return false;
    }

    private static void TryRefresh(object item)
    {
        foreach (string name in new[] { "RaiseRefreshEvent", "RaiseChangedEvent", "RaiseRefresh" })
        {
            var m = AccessTools.Method(item.GetType(), name, Type.EmptyTypes);
            if (m != null)
            {
                try { m.Invoke(item, null); Log.LogInfo("[FIR] Item refresh: " + name); return; }
                catch (Exception e) { Log.LogWarning("[FIR] Refresh failed: " + e.Message); }
            }
        }
        Log.LogInfo("[FIR] No known item refresh method; reopen inventory or restart game if icon is stale.");
    }

    // AccessTools.TypeByName searches every type in every loaded assembly, twice for a short
    // name like "SuccessfulResult", which can take half a second on a large mod list. Keep
    // what it finds.
    private static Type FindType(string name)
    {
        if (!Types.TryGetValue(name, out var type))
        {
            type = AccessTools.TypeByName(name);
            if (type != null) Types[name] = type;
        }
        return type;
    }

    // Same search as AccessTools.Property/Field, but cached, and a miss doesn't log a
    // HarmonyX warning.
    private static (PropertyInfo Property, FieldInfo Field) FindMember(Type t, string name)
    {
        if (!Members.TryGetValue((t, name), out var member))
        {
            member = (AccessTools.FindIncludingBaseTypes(t, x => x.GetProperty(name, AccessTools.all)),
                AccessTools.FindIncludingBaseTypes(t, x => x.GetField(name, AccessTools.all)));
            Members[(t, name)] = member;
        }
        return member;
    }

    private static object Read(object instance, string name)
    {
        if (instance == null) return null;
        var member = FindMember(instance.GetType(), name);
        return member.Property?.GetValue(instance) ?? member.Field?.GetValue(instance);
    }
    private static object ReadStatic(Type t, string name)
    {
        var member = FindMember(t, name);
        return member.Property?.GetValue(null) ?? member.Field?.GetValue(null);
    }
}

// Used only if the native control has no Unity UI Button.
public sealed class FirClickRelay : MonoBehaviour, IPointerClickHandler
{
    internal Action Click;
    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left) Click?.Invoke();
    }
}

public sealed class FirButtonBinding : MonoBehaviour
{
    internal UnityAction Listener;
}
