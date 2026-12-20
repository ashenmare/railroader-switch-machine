using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Game.State;
using Track;
using UI;
using UI.Common;
using UI.ContextMenu;
using UnityEngine;

namespace SwitchMachine
{
    // Two patches on the switch stand's click class, which is internal and in the global namespace, so it is found by name:
    //  - a prefix on Activate: a right click on an ordinary switch stand shows the home menu where the game only toasts "No context
    //    options available" (host only; a CTC switch and a client keep the game's own behavior);
    //  - a postfix on the TooltipInfo getter: a "Home: ..." line for a switch that has one (host only).
    // The hook bodies run inside a try that, on a failure, hands back the game's own behavior; five failures in a row of one hook stand
    // that hook down until the next world load (Machine.HookFailed); the poll is not affected.
    //
    // Checked at load: SwitchStandClick: internal class in the global namespace; public field node; public
    // Activate(PickableActivateEvent), Secondary calls the private ShowContextMenu which toasts for a non-CTC
    // switch; public TooltipInfo getter, its Text from TooltipText.
    // Checked at load: both methods are big enough not to be inlined into their callers (mono inlines under 20 bytes of IL or AggressiveInlining).
    // Checked at load: ContextMenu.Shared, IsShown, Hide(), Clear(), AddButton(ContextMenuQuadrant, string, Action), Show(string),
    // the same calls SwitchStandClick.ShowContextMenu makes; Toast.Present(string).
    internal static class Hooks
    {
        private static MethodInfo _activate, _tooltip;
        private static FieldInfo _node;

        // Finds both methods and the node field, and checks each method can carry a patch. Null when all is well, else what is wrong.
        // Checked at load: see the SwitchStandClick note above.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string Resolve()
        {
            _activate = null; _tooltip = null; _node = null;
            Type stand = typeof(TrackNode).Assembly.GetType("SwitchStandClick", false);
            if (stand == null) return "SwitchStandClick";
            FieldInfo node = stand.GetField("node", BindingFlags.Public | BindingFlags.Instance);
            if (node == null || node.FieldType != typeof(TrackNode)) return "SwitchStandClick.node";
            MethodInfo act = stand.GetMethod("Activate", BindingFlags.Public | BindingFlags.Instance, null,
                new[] { typeof(PickableActivateEvent) }, null);
            if (act == null || act.ReturnType != typeof(void)) return "SwitchStandClick.Activate(PickableActivateEvent)";
            string big = TooSmall(act, "SwitchStandClick.Activate");
            if (big != null) return big;
            MethodInfo get = stand.GetMethod("get_TooltipInfo", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (get == null || get.ReturnType != typeof(TooltipInfo)) return "SwitchStandClick.TooltipInfo";
            big = TooSmall(get, "SwitchStandClick.TooltipInfo");
            if (big != null) return big;
            _node = node; _activate = act; _tooltip = get;
            return null;
        }

        // Checked at load: see the inlining note above.
        internal static string TooSmall(MethodInfo m, string name)
        {
            MethodBody body = m.GetMethodBody();
            byte[] il = body == null ? null : body.GetILAsByteArray();
            if (il == null) return "the body of " + name;
            bool aggressive = (m.GetMethodImplementationFlags() & MethodImplAttributes.AggressiveInlining) != 0;
            if (Logic.MayInline(il.Length, aggressive))
                return name + " is small enough to be inlined into its callers (" + il.Length + " bytes of IL)";
            return null;
        }

        // Both or neither is the aim; a throw on the second leaves the first on, and Main records the group as failed (PatchOnce.Failed), so Live.Up stays false and the one that
        // went on does nothing until the game restarts (nothing is ever taken off, see PatchOnce).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Patch(Harmony harmony)
        {
            if (_activate == null || _tooltip == null || _node == null) throw new InvalidOperationException("the targets weren't resolved");
            harmony.Patch(_activate, prefix: new HarmonyMethod(typeof(Hooks), nameof(ActivatePrefix)));
            harmony.Patch(_tooltip, postfix: new HarmonyMethod(typeof(Hooks), nameof(TooltipPostfix)));
        }

        // Runs on every click on a switch stand. False skips the game's own Activate (the right-click toast). Parameter names are the
        // game's own (Harmony matches them); __instance is typed as the base class because the game's type is internal.
        internal static bool ActivatePrefix(MonoBehaviour __instance, PickableActivateEvent evt)
        {
            if (!Live.Up || Live.Down || Live.MenuDown || !Live.Enabled) return true;
            if (evt.Activation != PickableActivation.Secondary) return true;
            try { bool took = Menu.TryShow(__instance, _node); Machine.HookOk(Machine.MenuHook); return !took; }
            catch (Exception e) { Machine.HookFailed(Machine.MenuHook, e.GetType().Name); return true; }
        }

        // Runs while a switch stand is hovered. Constant strings only; nothing is built unless the switch has a home.
        internal static void TooltipPostfix(MonoBehaviour __instance, ref TooltipInfo __result)
        {
            if (!Live.Up || Live.Down || Live.TipDown || !Live.Enabled) return;
            try
            {
                string add = Menu.TooltipLine(__instance, _node);
                if (add != null) __result.Text = (__result.Text ?? "") + add;
                Machine.HookOk(Machine.TipHook);
            }
            catch (Exception e) { Machine.HookFailed(Machine.TipHook, e.GetType().Name); }
        }
    }

    internal static class Menu
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static TrackNode NodeOf(MonoBehaviour stand, FieldInfo field) => field.GetValue(stand) as TrackNode;

        // True when the home menu took the click (so the game's own Activate is skipped).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool TryShow(MonoBehaviour stand, FieldInfo field)
        {
            TrackNode node = NodeOf(stand, field);
            if (node == null) return false;
            if (!Logic.MenuApplies(Machine.IsHost(), true, node.IsCTCSwitch)) return false;
            Machine.Book?.Refresh();
            return Present(node.id, Machine.Book == null ? Logic.None : Machine.Book.HomeOf(node.id), Live.DefaultHome);
        }

        // The game's own menu: three buttons while the default home is None, four while it is Normal (Default, Normal, Reversed, None).
        // `stored` is what the book holds for the switch. False when there is no menu to show (the game's toast then runs).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Present(string id, int stored, int defaultHome)
        {
            UI.ContextMenu.ContextMenu menu = UI.ContextMenu.ContextMenu.Shared;
            if (menu == null) return false;
            if (UI.ContextMenu.ContextMenu.IsShown) menu.Hide();
            menu.Clear();
            int current = Logic.MenuCurrent(stored, defaultHome);
            foreach (int option in Logic.MenuOptions(defaultHome)) Add(menu, id, option, current, stored, defaultHome);
            menu.Show("Switch");
            return true;
        }

        private static void Add(UI.ContextMenu.ContextMenu menu, string id, int option, int current, int stored, int defaultHome)
        {
            menu.AddButton(ContextMenuQuadrant.General, Logic.MenuLabel(option, current, defaultHome), () => Choose(id, option, stored, defaultHome));
        }

        // A button's action: set it, say so. A failure here is the game's click handler's to catch, so it is caught here.
        private static void Choose(string id, int option, int stored, int defaultHome)
        {
            try
            {
                Machine.SetHome(id, Logic.MenuStores(option, stored, defaultHome));
                Toast.Present(Logic.MenuToast(option, defaultHome));
            }
            catch (Exception ex) { Machine.HookFailed(Machine.MenuHook, ex.GetType().Name); }
        }

        // The hover line, host only, for an ordinary switch with a home.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string TooltipLine(MonoBehaviour stand, FieldInfo field)
        {
            if (Machine.Book == null || !Machine.IsHost()) return null;
            TrackNode node = NodeOf(stand, field);
            if (node == null || node.IsCTCSwitch) return null;
            return Logic.TooltipLine(Machine.Book.HomeOf(node.id), Live.DefaultHome);
        }
    }
}
