using BepInEx;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.UI;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;

namespace InventoryTabsHotkey
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class InventoryTabsHotkeyPlugin : BaseUnityPlugin
    {
        private const string PluginGuid = "com.desze.invtabshotkey";
        private const string PluginName = "desze-Inventory Tabs Hotkey";
        private const string PluginVersion = "1.2.2";

        private const BindingFlags DeclaredInstance =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static ConfigEntry<KeyboardShortcut> _nextTabKey;
        private static ConfigEntry<KeyboardShortcut> _prevTabKey;
        private static ConfigEntry<bool> _enableInMainMenu;
        private Dictionary<EInventoryTab, ConfigEntry<KeyboardShortcut>> _jumpKeys;

        private FieldInfo _controllerField;
        private FieldInfo _tabsField;
        private PropertyInfo _selectedIndexProperty;
        private MethodInfo _showMethod;
        private MethodInfo _tryHideMethod;
        private FieldInfo _tabDictionaryField;

        private bool _controllerResolved;
        private bool _controllerResolveFailed;
        private bool _dictionaryResolveFailed;

        private void Awake()
        {
            _nextTabKey = Config.Bind(
                "Hotkeys",
                "Next Tab",
                new KeyboardShortcut(KeyCode.E),
                "Moves to the next inventory tab.");

            _prevTabKey = Config.Bind(
                "Hotkeys",
                "Previous Tab",
                new KeyboardShortcut(KeyCode.Q),
                "Moves to the previous inventory tab.");

            _enableInMainMenu = Config.Bind(
                "General",
                "Enable in the main menu",
                true,
                "If disabled, the mod won't do anything while you're in the main menu" +
                "(it will still work normally in raid).");

            _jumpKeys = new Dictionary<EInventoryTab, ConfigEntry<KeyboardShortcut>>
            {
                [EInventoryTab.Overall] = Config.Bind(
                    "Jump To Tab", "Overall Tab", new KeyboardShortcut(KeyCode.C),
                    "Jumps directly to the Overall tab."),
                [EInventoryTab.Gear] = Config.Bind(
                    "Jump To Tab", "Gear Tab", new KeyboardShortcut(KeyCode.G),
                    "Jumps directly to the Gear tab."),
                [EInventoryTab.Health] = Config.Bind(
                    "Jump To Tab", "Health Tab", new KeyboardShortcut(KeyCode.R),
                    "Jumps directly to the Health tab."),
                [EInventoryTab.Skills] = Config.Bind(
                    "Jump To Tab", "Skills Tab", new KeyboardShortcut(KeyCode.J),
                    "Jumps directly to the Skills tab."),
                [EInventoryTab.Map] = Config.Bind(
                    "Jump To Tab", "Map Tab", new KeyboardShortcut(KeyCode.M),
                    "Jumps directly to the Map tab."),
                [EInventoryTab.Notes] = Config.Bind(
                    "Jump To Tab", "Tasks Tab", new KeyboardShortcut(KeyCode.T),
                    "Jumps directly to the Tasks tab."),
                [EInventoryTab.Achievements] = Config.Bind(
                    "Jump To Tab", "Achievements Tab", new KeyboardShortcut(KeyCode.K),
                    "Jumps directly to the Achievements tab."),
                [EInventoryTab.Prestige] = Config.Bind(
                    "Jump To Tab", "Prestige Tab", new KeyboardShortcut(KeyCode.L),
                    "Jumps directly to the Prestige tab."),
            };

            Logger.LogInfo("[InventoryTabsHotkey] Successfully Loaded.");
        }

        private void Update()
        {
            if (_controllerResolveFailed)
            {
                return;
            }

            int shiftDirection = 0;
            EInventoryTab? jumpTarget = null;

            if (_nextTabKey.Value.IsDown())
            {
                shiftDirection = 1;
            }
            else if (_prevTabKey.Value.IsDown())
            {
                shiftDirection = -1;
            }
            else
            {
                foreach (KeyValuePair<EInventoryTab, ConfigEntry<KeyboardShortcut>> jumpKey in _jumpKeys)
                {
                    if (jumpKey.Value.Value.IsDown())
                    {
                        jumpTarget = jumpKey.Key;
                        break;
                    }
                }
            }

            if (shiftDirection == 0 && jumpTarget == null)
            {
                return;
            }

            if (!Singleton<GameWorld>.Instantiated && !_enableInMainMenu.Value)
            {
                return;
            }

            if (shiftDirection != 0)
            {
                ShiftTab(shiftDirection);
            }
            else
            {
                JumpToTab(jumpTarget.Value);
            }
        }

        private void ShiftTab(int direction)
        {
            if (!TryGetController(out InventoryScreen inventoryScreen, out object controller))
            {
                return;
            }

            Tab[] allTabs = _tabsField.GetValue(controller) as Tab[];
            if (allTabs == null || allTabs.Length == 0)
            {
                return;
            }

            int currentIndex = (int)_selectedIndexProperty.GetValue(controller, null);
            if (currentIndex < 0)
            {
                return;
            }

            int nextIndex = ((currentIndex + direction) % allTabs.Length + allTabs.Length) % allTabs.Length;
            SwitchTo(controller, allTabs[nextIndex]);
        }

        private void JumpToTab(EInventoryTab tab)
        {
            if (!TryGetController(out InventoryScreen inventoryScreen, out object controller))
            {
                return;
            }

            IReadOnlyDictionary<EInventoryTab, Tab> tabDictionary = GetTabDictionary(inventoryScreen);
            if (tabDictionary == null || !tabDictionary.TryGetValue(tab, out Tab targetTab) || targetTab == null)
            {
                return;
            }

            SwitchTo(controller, targetTab);
        }

        private void SwitchTo(object controller, Tab tab)
        {
            try
            {
                _tryHideMethod.Invoke(controller, null);
                _showMethod.Invoke(controller, new object[] { tab, true });
            }
            catch (Exception e)
            {
                Logger.LogError($"[InventoryTabsHotkey] Switching tabs threw: {e.InnerException ?? e}");
            }
        }

        private bool TryGetController(out InventoryScreen inventoryScreen, out object controller)
        {
            controller = null;
            inventoryScreen = null;

            if (IsTypingInTextField())
            {
                return false;
            }

            if (IsHoldingLeftMouseButton())
            {
                return false;
            }

            inventoryScreen = Singleton<CommonUI>.Instance?.InventoryScreen;
            if (inventoryScreen == null || !inventoryScreen.isActiveAndEnabled)
            {
                return false;
            }

            if (!ResolveController(inventoryScreen))
            {
                return false;
            }

            controller = _controllerField.GetValue(inventoryScreen);
            if (controller == null)
            {
                return false;
            }

            return true;
        }

        private bool ResolveController(InventoryScreen inventoryScreen)
        {
            if (_controllerResolved)
            {
                return true;
            }

            foreach (FieldInfo field in GetAllFields(inventoryScreen.GetType()))
            {
                if (TryMatchController(field))
                {
                    _controllerField = field;
                    _controllerResolved = true;
                    Logger.LogInfo($"[InventoryTabsHotkey] Found tab controller: field '{field.Name}' of type '{field.FieldType.Name}'.");
                    return true;
                }
            }

            _controllerResolveFailed = true;
            Logger.LogError("[InventoryTabsHotkey] Could not find the tab controller on InventoryScreen." +
                            "The inventory screen was probably restructured in this game version." +
                            "Check the warnings above this line, and re-decompile InventoryScreen to compare.");
            return false;
        }

        private bool TryMatchController(FieldInfo field)
        {
            Type controllerType = field.FieldType;
            if (controllerType.IsPrimitive || controllerType.IsEnum || controllerType.IsArray ||
                controllerType.IsInterface || controllerType == typeof(string))
            {
                return false;
            }

            FieldInfo tabsField = null;
            MethodInfo showMethod = null;
            MethodInfo tryHideMethod = null;
            PropertyInfo namedIndexProperty = null;
            PropertyInfo anyIntProperty = null;
            int intPropertyCount = 0;

            for (Type type = controllerType; type != null && type != typeof(object); type = type.BaseType)
            {
                foreach (FieldInfo f in type.GetFields(DeclaredInstance))
                {
                    if (tabsField == null && f.FieldType == typeof(Tab[]))
                    {
                        tabsField = f;
                    }
                }

                foreach (MethodInfo m in type.GetMethods(DeclaredInstance))
                {
                    ParameterInfo[] parameters = m.GetParameters();

                    if (m.ReturnType == typeof(void) && parameters.Length == 2 &&
                        parameters[0].ParameterType == typeof(Tab) && parameters[1].ParameterType == typeof(bool))
                    {
                        if (m.Name == "Show")
                        {
                            showMethod = m;
                        }
                        else if (m.Name == "SelectTab" && showMethod == null)
                        {
                            showMethod = m;
                        }
                    }
                    else if (m.Name == "TryHide" && parameters.Length == 0 && tryHideMethod == null)
                    {
                        tryHideMethod = m;
                    }
                }

                foreach (PropertyInfo p in type.GetProperties(DeclaredInstance))
                {
                    if (p.PropertyType != typeof(int) || p.GetIndexParameters().Length != 0 || p.GetGetMethod(true) == null)
                    {
                        continue;
                    }

                    if (p.Name == "SelectedTabIndex")
                    {
                        namedIndexProperty = p;
                    }

                    anyIntProperty = p;
                    intPropertyCount++;
                }
            }

            if (tabsField == null)
            {
                return false;
            }

            PropertyInfo indexProperty = namedIndexProperty ?? (intPropertyCount == 1 ? anyIntProperty : null);

            if (showMethod == null || tryHideMethod == null || indexProperty == null)
            {
                Logger.LogWarning($"[InventoryTabsHotkey] '{controllerType.Name}' (field '{field.Name}') has a Tab[] but is missing:" +
                                  (showMethod == null ? "Show(Tab, bool) " : "") +
                                  (tryHideMethod == null ? "TryHide() " : "") +
                                  (indexProperty == null ? "SelectedTabIndex " : "") +
                                  "a member was probably renamed in this game version.");
                return false;
            }

            _tabsField = tabsField;
            _showMethod = showMethod;
            _tryHideMethod = tryHideMethod;
            _selectedIndexProperty = indexProperty;
            return true;
        }

        private IReadOnlyDictionary<EInventoryTab, Tab> GetTabDictionary(InventoryScreen inventoryScreen)
        {
            if (_dictionaryResolveFailed)
            {
                return null;
            }

            if (_tabDictionaryField == null)
            {
                foreach (FieldInfo field in GetAllFields(inventoryScreen.GetType()))
                {
                    if (typeof(IReadOnlyDictionary<EInventoryTab, Tab>).IsAssignableFrom(field.FieldType))
                    {
                        _tabDictionaryField = field;
                        break;
                    }
                }

                if (_tabDictionaryField == null)
                {
                    _dictionaryResolveFailed = true;
                    Logger.LogError("[InventoryTabsHotkey] Could not find the EInventoryTab -> Tab dictionary on InventoryScreen." +
                                    "Hotkeys are disabled (Q/E cycling still works).");
                    return null;
                }
            }

            return _tabDictionaryField.GetValue(inventoryScreen) as IReadOnlyDictionary<EInventoryTab, Tab>;
        }

        private static IEnumerable<FieldInfo> GetAllFields(Type type)
        {
            for (; type != null && type != typeof(MonoBehaviour) && type != typeof(object); type = type.BaseType)
            {
                foreach (FieldInfo field in type.GetFields(DeclaredInstance))
                {
                    yield return field;
                }
            }
        }

        private bool IsTypingInTextField()
        {
            GameObject selected = EventSystem.current?.currentSelectedGameObject;
            return selected != null && selected.GetComponent<TMPro.TMP_InputField>() != null;
        }

        private bool IsHoldingLeftMouseButton()
        {
            return Input.GetMouseButton(0);
        }
    }
}
