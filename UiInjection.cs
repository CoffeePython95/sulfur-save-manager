using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.UI;
using System;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SulfurSaveManager;

internal static class UiInjection
{
    private const string PauseButtonName = "SulfurSaveManagerButton";
    private const string MenuButtonName = "SulfurSaveManagerMenuButton";

    internal static void EnsurePauseButton(PauseMenu menu)
    {
        try
        {
            GameObject menuList = GetField<GameObject>(menu, "menuList");
            GameObject template = GetField<GameObject>(menu, "optionsButton");
            if (menuList == null)
            {
                Transform fallback = menu.transform.Find("MenuList");
                menuList = fallback != null ? fallback.gameObject : null;
            }
            if (menuList == null)
            {
                return;
            }

            Transform parent = menuList.transform;
            if (parent.Find(PauseButtonName) != null)
            {
                return;
            }

            if (template == null)
            {
                template = FirstButtonObject(parent);
            }
            if (template == null)
            {
                return;
            }

            GameObject clone = UnityEngine.Object.Instantiate(template, parent, false);
            clone.name = PauseButtonName;
            clone.SetActive(true);
            clone.transform.SetSiblingIndex(Mathf.Min(template.transform.GetSiblingIndex() + 1, parent.childCount - 1));
            PrepareButton(clone, "SAVE MANAGER", delegate
            {
                if (SaveManagerController.Instance != null)
                {
                    SaveManagerController.Instance.OpenFromPause();
                }
            });

            RectTransform menuRect = menuList.GetComponent<RectTransform>();
            if (menuRect != null)
            {
                float needed = 100f * (parent.childCount + 1);
                if (menuRect.sizeDelta.y < needed)
                {
                    menuRect.sizeDelta = new Vector2(menuRect.sizeDelta.x, needed);
                }
            }

            Plugin.Log.LogInfo("Pause menu: added Save Manager button.");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not add the pause menu button: " + ex);
        }
    }

    internal static void EnsureMainMenuButton(MenuManager menu)
    {
        try
        {
            GameObject template = GetField<GameObject>(menu, "newGameButton");
            if (template == null)
            {
                return;
            }

            Transform parent = template.transform.parent;
            if (parent == null || parent.Find(MenuButtonName) != null)
            {
                return;
            }

            GameObject clone = UnityEngine.Object.Instantiate(template, parent, false);
            clone.name = MenuButtonName;
            clone.SetActive(true);
            clone.transform.SetSiblingIndex(Mathf.Min(template.transform.GetSiblingIndex() + 1, parent.childCount - 1));
            PrepareButton(clone, "LOAD GAME", delegate
            {
                if (SaveManagerController.Instance != null)
                {
                    SaveManagerController.Instance.OpenFromMenu();
                }
            });

            LayoutRebuilder.ForceRebuildLayoutImmediate(parent as RectTransform);
            Plugin.Log.LogInfo("Main menu: added Load Game button.");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not add the main menu button: " + ex);
        }
    }

    private static void PrepareButton(GameObject clone, string label, Action action)
    {
        foreach (Button button in clone.GetComponentsInChildren<Button>(true))
        {
            button.onClick.RemoveAllListeners();
            for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
            {
                button.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
            }
        }

        foreach (MonoBehaviour behaviour in clone.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (behaviour == null)
            {
                continue;
            }

            string typeName = behaviour.GetType().FullName ?? "";
            if (typeName == "I2.Loc.Localize" || behaviour.GetType().Name == "Localize")
            {
                behaviour.enabled = false;
            }
        }

        TextMeshProUGUI text = clone.GetComponentInChildren<TextMeshProUGUI>(true);
        if (text != null)
        {
            text.text = label;
            text.textWrappingMode = TextWrappingModes.NoWrap;
        }

        Button rootButton = clone.GetComponent<Button>();
        if (rootButton == null)
        {
            rootButton = clone.GetComponentInChildren<Button>(true);
        }
        if (rootButton != null)
        {
            rootButton.onClick.AddListener(delegate { action(); });
        }
    }

    private static GameObject FirstButtonObject(Transform parent)
    {
        foreach (Button button in parent.GetComponentsInChildren<Button>(true))
        {
            if (button != null && button.gameObject.activeInHierarchy)
            {
                return button.gameObject;
            }
        }
        return null;
    }

    private static T GetField<T>(object instance, string name) where T : class
    {
        FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance |
            BindingFlags.Public | BindingFlags.NonPublic);
        return field != null ? field.GetValue(instance) as T : null;
    }
}
