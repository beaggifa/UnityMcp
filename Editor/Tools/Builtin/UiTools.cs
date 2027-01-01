using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp.Editor
{
    public static class UiTools
    {
        [McpTool("manage_ui", Description = "Create and edit uGUI / TextMeshPro UI elements: canvases, images, texts, buttons, text and rect properties.", Groups = new[] { "ui" })]
        public static JObject manage_ui(JObject args, McpToolContext ctx)
        {
            string action = ToolHelpers.Action(args);
            switch (action)
            {
                case "create_canvas":
                    return CreateCanvas(args);
                case "create_element":
                    return CreateElement(args);
                case "set_text":
                    return SetText(args);
                case "set_rect":
                    return SetRect(args);
                case "get_info":
                    return GetInfo(args);
                case "create_event_system":
                    return CreateEventSystem(args);
                case "set_canvas_group":
                    return SetCanvasGroup(args);
                case "set_raycast_target":
                    return SetRaycastTarget(args);
                default:
                    return ToolResult.Error("Unknown action for manage_ui: " + action, new JObject { ["action"] = action }, "invalid_action");
            }
        }

        public static JObject manage_ui_Schema()
        {
            return ToolSchemaBuilder.Tool(
                "Create and edit uGUI and TextMeshPro UI elements: canvases, elements, EventSystem, CanvasGroup and raycast targets.",
                new[] { "create_canvas", "create_element", "set_text", "set_rect", "get_info", "create_event_system", "set_canvas_group", "set_raycast_target" },
                ToolSchemaBuilder.Prop("target", ToolSchemaBuilder.String("UI element path or name")),
                ToolSchemaBuilder.Prop("parent", ToolSchemaBuilder.String("Parent transform path (defaults to first Canvas)")),
                ToolSchemaBuilder.Prop("name", ToolSchemaBuilder.String("Element name")),
                ToolSchemaBuilder.Prop("elementType", ToolSchemaBuilder.String("Element type for create_element", "empty", "image", "text", "button", "textmeshpro")),
                ToolSchemaBuilder.Prop("renderMode", ToolSchemaBuilder.String("Canvas render mode", "ScreenSpaceOverlay", "ScreenSpaceCamera", "WorldSpace")),
                ToolSchemaBuilder.Prop("sortingOrder", ToolSchemaBuilder.Integer("Canvas sorting order")),
                ToolSchemaBuilder.Prop("scaleWithScreenSize", ToolSchemaBuilder.Boolean("Use CanvasScaler ScaleWithScreenSize")),
                ToolSchemaBuilder.Prop("referenceResolution", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "Scaler reference resolution [width, height]")),
                ToolSchemaBuilder.Prop("anchoredPosition", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "[x, y] anchored position")),
                ToolSchemaBuilder.Prop("sizeDelta", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "[width, height] size delta")),
                ToolSchemaBuilder.Prop("anchorMin", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "[x, y] anchor min")),
                ToolSchemaBuilder.Prop("anchorMax", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "[x, y] anchor max")),
                ToolSchemaBuilder.Prop("pivot", ToolSchemaBuilder.Array(ToolSchemaBuilder.Number(null), "[x, y] pivot")),
                ToolSchemaBuilder.Prop("text", ToolSchemaBuilder.String("Text content")),
                ToolSchemaBuilder.Prop("label", ToolSchemaBuilder.String("Button label text")),
                ToolSchemaBuilder.Prop("fontSize", ToolSchemaBuilder.Number("Font size")),
                ToolSchemaBuilder.Prop("color", ToolSchemaBuilder.String("Color as [r,g,b,a] array, {r,g,b,a} object or hex string")),
                ToolSchemaBuilder.Prop("sprite", ToolSchemaBuilder.String("Sprite asset path for Image")),
                ToolSchemaBuilder.Prop("alpha", ToolSchemaBuilder.Number("CanvasGroup alpha (0-1) for set_canvas_group")),
                ToolSchemaBuilder.Prop("interactable", ToolSchemaBuilder.Boolean("CanvasGroup interactable for set_canvas_group")),
                ToolSchemaBuilder.Prop("blocksRaycasts", ToolSchemaBuilder.Boolean("CanvasGroup blocksRaycasts for set_canvas_group")),
                ToolSchemaBuilder.Prop("raycastTarget", ToolSchemaBuilder.Boolean("Graphic raycastTarget for set_raycast_target")));
        }

        private static JObject CreateCanvas(JObject args)
        {
            string name = ToolArgs.GetString(args, "name", "Canvas") ?? "Canvas";
            var go = new GameObject(name, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "Create Canvas");
            Canvas canvas = go.AddComponent<Canvas>();
            string modeText = ToolArgs.GetString(args, "renderMode", "ScreenSpaceOverlay") ?? "ScreenSpaceOverlay";
            RenderMode mode;
            switch (modeText.Trim().ToLowerInvariant())
            {
                case "screenspaceoverlay":
                case "overlay":
                    mode = RenderMode.ScreenSpaceOverlay;
                    break;
                case "screenspacecamera":
                case "camera":
                    mode = RenderMode.ScreenSpaceCamera;
                    break;
                case "worldspace":
                case "world":
                    mode = RenderMode.WorldSpace;
                    break;
                default:
                    return ToolResult.Error("Unknown renderMode: " + modeText, null, "invalid_params");
            }
            canvas.renderMode = mode;
            canvas.sortingOrder = ToolArgs.GetInt(args, "sortingOrder", 0);

            bool scalerAdded = false;
            Type scalerType = FindType("UnityEngine.UI.CanvasScaler");
            if (scalerType != null)
            {
                Component scaler = Undo.AddComponent(go, scalerType);
                if (scaler != null)
                {
                    scalerAdded = true;
                    bool scaleWithScreenSize = ToolArgs.GetBool(args, "scaleWithScreenSize", true);
                    if (scaleWithScreenSize)
                    {
                        PropertyInfo scaleModeProp = scalerType.GetProperty("uiScaleMode", BindingFlags.Public | BindingFlags.Instance);
                        if (scaleModeProp != null && scaleModeProp.CanWrite)
                        {
                            scaleModeProp.SetValue(scaler, Enum.Parse(scaleModeProp.PropertyType, "ScaleWithScreenSize"), null);
                        }
                        Vector2 reference = new Vector2(1920f, 1080f);
                        Vector2 parsedRef;
                        if (args != null && args["referenceResolution"] != null && TryVector2(args["referenceResolution"], out parsedRef))
                        {
                            reference = parsedRef;
                        }
                        SetProperty(scaler, "referenceResolution", reference);
                    }
                }
            }
            Type raycasterType = FindType("UnityEngine.UI.GraphicRaycaster");
            bool raycasterAdded = false;
            if (raycasterType != null)
            {
                raycasterAdded = Undo.AddComponent(go, raycasterType) != null;
            }
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Canvas created", CanvasInfo(go.GetComponent<Canvas>(), scalerAdded, raycasterAdded));
        }

        private static JObject CanvasInfo(Canvas canvas, bool scalerAdded, bool raycasterAdded)
        {
            GameObject go = canvas.gameObject;
            var data = new JObject
            {
                ["gameObject"] = ToolHelpers.GameObjectSummary(go),
                ["renderMode"] = canvas.renderMode.ToString(),
                ["sortingOrder"] = canvas.sortingOrder,
                ["scaleFactor"] = canvas.scaleFactor,
                ["hasCanvasScaler"] = scalerAdded,
                ["hasGraphicRaycaster"] = raycasterAdded
            };
            Type scalerType = FindType("UnityEngine.UI.CanvasScaler");
            if (scalerType != null)
            {
                Component scaler = go.GetComponent(scalerType);
                if (scaler != null)
                {
                    object scaleMode = GetPropertyValue(scaler, "uiScaleMode");
                    data["uiScaleMode"] = scaleMode != null ? scaleMode.ToString() : null;
                    object reference = GetPropertyValue(scaler, "referenceResolution");
                    if (reference is Vector2)
                    {
                        Vector2 v = (Vector2)reference;
                        data["referenceResolution"] = new JArray(v.x, v.y);
                    }
                }
            }
            return data;
        }

        private static JObject CreateElement(JObject args)
        {
            string type = (ToolArgs.GetString(args, "elementType", ToolArgs.GetString(args, "type", "empty")) ?? "empty").Trim().ToLowerInvariant();
            if (type == "panel")
            {
                type = "image";
            }
            if (type == "tmp")
            {
                type = "textmeshpro";
            }
            Transform parent = ResolveParent(args);
            if (parent == null)
            {
                return ToolResult.Error("No parent found; create a Canvas first with create_canvas or pass parent", null, "not_found");
            }
            Type tmpType = FindType("TMPro.TextMeshProUGUI");
            Type textType = FindType("UnityEngine.UI.Text");
            Type imageType = FindType("UnityEngine.UI.Image");
            Type buttonType = FindType("UnityEngine.UI.Button");
            if ((type == "text" || type == "button") && textType == null)
            {
                return ToolResult.Error("uGUI (UnityEngine.UI) is not available in this project", null, "ugui_unavailable");
            }
            if (type == "image" && imageType == null)
            {
                return ToolResult.Error("uGUI (UnityEngine.UI) is not available in this project", null, "ugui_unavailable");
            }
            if (type == "button" && buttonType == null)
            {
                return ToolResult.Error("uGUI (UnityEngine.UI) is not available in this project", null, "ugui_unavailable");
            }
            if (type == "textmeshpro" && tmpType == null)
            {
                return ToolResult.Error("TextMeshPro is not available in this project (TMPro.TextMeshProUGUI not found)", null, "tmp_unavailable");
            }
            if (type != "empty" && type != "image" && type != "text" && type != "button" && type != "textmeshpro")
            {
                return ToolResult.Error("Unknown elementType: " + type + " (use empty, image, text, button or textmeshpro)", null, "invalid_params");
            }
            string name = ToolArgs.GetString(args, "name", null);
            if (string.IsNullOrEmpty(name))
            {
                name = type == "textmeshpro" ? "Text (TMP)" : char.ToUpperInvariant(type[0]) + type.Substring(1);
            }
            var go = new GameObject(name, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "Create UI " + name);
            go.transform.SetParent(parent, false);
            RectTransform rect = (RectTransform)go.transform;
            DefaultRect(type, rect);
            ApplyRect(rect, args);

            Color color = Color.white;
            bool hasColor = args != null && args["color"] != null && ToolHelpers.TryColor(args["color"], out color);
            if (type == "image" || type == "button")
            {
                Component image = Undo.AddComponent(go, imageType);
                SetProperty(image, "color", hasColor ? color : Color.white);
                string spritePath = ToolArgs.GetString(args, "sprite", null);
                if (!string.IsNullOrEmpty(spritePath))
                {
                    string normalized = ToolHelpers.NormalizeAssetPath(spritePath);
                    Sprite sprite = normalized != null ? AssetDatabase.LoadAssetAtPath<Sprite>(normalized) : null;
                    if (sprite == null)
                    {
                        return ToolResult.Error("Sprite asset not found: " + spritePath, new JObject { ["created"] = ToolHelpers.GetTransformPath(go.transform) }, "not_found");
                    }
                    SetProperty(image, "sprite", sprite);
                }
                if (type == "button")
                {
                    Component button = Undo.AddComponent(go, buttonType);
                    if (button != null)
                    {
                        SetProperty(button, "targetGraphic", image);
                        string labelText = ToolArgs.GetString(args, "label", ToolArgs.GetString(args, "text", "Button"));
                        if (!string.IsNullOrEmpty(labelText))
                        {
                            CreateButtonLabel(go, labelText, textType, hasColor ? color : Color.white);
                        }
                    }
                }
            }
            else if (type == "text")
            {
                Component text = Undo.AddComponent(go, textType);
                SetProperty(text, "text", ToolArgs.GetString(args, "text", "Text") ?? string.Empty);
                SetProperty(text, "fontSize", ToolArgs.GetInt(args, "fontSize", 24));
                SetProperty(text, "color", hasColor ? color : Color.white);
                SetProperty(text, "alignment", TextAnchor.MiddleCenter);
                SetProperty(text, "raycastTarget", false);
                Font font = GetBuiltinFont();
                if (font != null)
                {
                    SetProperty(text, "font", font);
                }
            }
            else if (type == "textmeshpro")
            {
                Component tmp = Undo.AddComponent(go, tmpType);
                if (tmp == null)
                {
                    return ToolResult.Error("Failed to add TextMeshProUGUI component", null, "tmp_unavailable");
                }
                SetProperty(tmp, "text", ToolArgs.GetString(args, "text", "Text") ?? string.Empty);
                SetProperty(tmp, "fontSize", ToolHelpers.GetFloat(args, "fontSize", 24f));
                SetProperty(tmp, "color", hasColor ? color : Color.white);
            }
            EditorUtility.SetDirty(go);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("UI element created: " + name, ElementInfo(go));
        }

        private static void CreateButtonLabel(GameObject buttonGo, string labelText, Type textType, Color color)
        {
            if (textType == null)
            {
                return;
            }
            var labelGo = new GameObject("Text", typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(labelGo, "Create Button Label");
            labelGo.transform.SetParent(buttonGo.transform, false);
            RectTransform rect = (RectTransform)labelGo.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            Component text = Undo.AddComponent(labelGo, textType);
            if (text != null)
            {
                SetProperty(text, "text", labelText);
                SetProperty(text, "alignment", TextAnchor.MiddleCenter);
                SetProperty(text, "color", color == Color.white ? Color.black : color);
                SetProperty(text, "fontSize", 18);
                SetProperty(text, "raycastTarget", false);
                Font font = GetBuiltinFont();
                if (font != null)
                {
                    SetProperty(text, "font", font);
                }
            }
        }

        private static Transform ResolveParent(JObject args)
        {
            string parentPath = ToolArgs.GetString(args, "parent", ToolArgs.GetString(args, "canvas", null));
            if (!string.IsNullOrEmpty(parentPath))
            {
                GameObject parentGo = ToolHelpers.FindGameObject(parentPath);
                return parentGo != null ? parentGo.transform : null;
            }
            List<GameObject> all = ToolHelpers.FindSceneGameObjects(true);
            GameObject selected = null;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].GetComponent<Canvas>() != null)
                {
                    selected = all[i];
                    break;
                }
            }
            return selected != null ? selected.transform : null;
        }

        private static void DefaultRect(string type, RectTransform rect)
        {
            switch (type)
            {
                case "text":
                case "textmeshpro":
                    rect.sizeDelta = new Vector2(200f, 40f);
                    break;
                case "image":
                case "button":
                    rect.sizeDelta = new Vector2(120f, 40f);
                    break;
                default:
                    rect.sizeDelta = new Vector2(100f, 100f);
                    break;
            }
        }

        private static JObject CreateEventSystem(JObject args)
        {
            Type eventSystemType = FindType("UnityEngine.EventSystems.EventSystem");
            if (eventSystemType == null)
            {
                return ToolResult.Error("EventSystem type not found (uGUI/EventSystems unavailable in this project)", null, "ugui_unavailable");
            }
            List<GameObject> all = ToolHelpers.FindSceneGameObjects(true);
            for (int i = 0; i < all.Count; i++)
            {
                Component existing = all[i].GetComponent(eventSystemType);
                if (existing != null)
                {
                    return ToolResult.Success("EventSystem already exists", new JObject
                    {
                        ["gameObject"] = ToolHelpers.GameObjectSummary(existing.gameObject),
                        ["created"] = false,
                        ["inputModule"] = FindInputModule(existing.gameObject)
                    });
                }
            }
            var go = new GameObject("EventSystem");
            Undo.RegisterCreatedObjectUndo(go, "Create EventSystem");
            Undo.AddComponent(go, eventSystemType);
            string moduleName = null;
            Type standaloneType = FindType("UnityEngine.EventSystems.StandaloneInputModule");
            Type inputSystemType = FindType("UnityEngine.InputSystem.UI.InputSystemUIInputModule");
            if (standaloneType != null)
            {
                if (Undo.AddComponent(go, standaloneType) != null)
                {
                    moduleName = "StandaloneInputModule";
                }
            }
            else if (inputSystemType != null)
            {
                if (Undo.AddComponent(go, inputSystemType) != null)
                {
                    moduleName = "InputSystemUIInputModule";
                }
            }
            EditorUtility.SetDirty(go);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("EventSystem created", new JObject
            {
                ["gameObject"] = ToolHelpers.GameObjectSummary(go),
                ["created"] = true,
                ["inputModule"] = moduleName
            });
        }

        private static string FindInputModule(GameObject go)
        {
            string[] names = { "UnityEngine.EventSystems.StandaloneInputModule", "UnityEngine.InputSystem.UI.InputSystemUIInputModule" };
            for (int i = 0; i < names.Length; i++)
            {
                Type type = FindType(names[i]);
                if (type != null && go.GetComponent(type) != null)
                {
                    return type.Name;
                }
            }
            return null;
        }

        private static JObject SetCanvasGroup(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            CanvasGroup group = go.GetComponent<CanvasGroup>();
            bool added = false;
            if (group == null)
            {
                group = Undo.AddComponent<CanvasGroup>(go);
                added = true;
            }
            if (group == null)
            {
                return ToolResult.Error("Failed to add CanvasGroup to " + go.name, null, "exception");
            }
            if (args != null && args["alpha"] != null)
            {
                group.alpha = Mathf.Clamp01(args["alpha"].Value<float>());
            }
            if (args != null && args["interactable"] != null)
            {
                group.interactable = args["interactable"].Value<bool>();
            }
            if (args != null && args["blocksRaycasts"] != null)
            {
                group.blocksRaycasts = args["blocksRaycasts"].Value<bool>();
            }
            EditorUtility.SetDirty(group);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("CanvasGroup updated", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["added"] = added,
                ["alpha"] = group.alpha,
                ["interactable"] = group.interactable,
                ["blocksRaycasts"] = group.blocksRaycasts,
                ["ignoreParentGroups"] = group.ignoreParentGroups
            });
        }

        private static JObject SetRaycastTarget(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            if (args == null || args["raycastTarget"] == null)
            {
                return ToolResult.Error("Missing required argument: raycastTarget", null, "invalid_params");
            }
            bool value = args["raycastTarget"].Value<bool>();
            Type graphicType = FindType("UnityEngine.UI.Graphic");
            Component graphic = null;
            if (graphicType != null)
            {
                graphic = go.GetComponent(graphicType);
            }
            if (graphic == null)
            {
                Type tmpType = FindType("TMPro.TMP_Text");
                if (tmpType != null)
                {
                    graphic = go.GetComponent(tmpType);
                }
            }
            if (graphic == null)
            {
                return ToolResult.Error("GameObject has no Graphic component: " + go.name, new JObject { ["gameObject"] = ToolHelpers.GetTransformPath(go.transform) }, "not_found");
            }
            Undo.RecordObject(graphic, "Set Raycast Target");
            if (!SetProperty(graphic, "raycastTarget", value))
            {
                return ToolResult.Error("Graphic does not expose a writable raycastTarget property", null, "invalid_operation");
            }
            EditorUtility.SetDirty(graphic);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Raycast target updated", new JObject
            {
                ["gameObject"] = ToolHelpers.GetTransformPath(go.transform),
                ["component"] = graphic.GetType().Name,
                ["raycastTarget"] = value
            });
        }

        private static JObject SetText(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            string text = ToolArgs.GetString(args, "text", null);
            if (text == null)
            {
                return ToolResult.Error("Missing required argument: text", null, "invalid_params");
            }
            Type textType = FindType("UnityEngine.UI.Text");
            Type tmpType = FindType("TMPro.TextMeshProUGUI");
            Component component = textType != null ? go.GetComponent(textType) : null;
            if (component == null && tmpType != null)
            {
                component = go.GetComponent(tmpType);
            }
            if (component == null)
            {
                return ToolResult.Error("GameObject has no uGUI Text or TextMeshProUGUI component: " + go.name, new JObject { ["gameObject"] = ToolHelpers.GetTransformPath(go.transform) }, "not_text_element");
            }
            Undo.RecordObject(component, "Set UI Text");
            if (!SetProperty(component, "text", text))
            {
                return ToolResult.Error("Component does not expose a writable text property", null, "invalid_operation");
            }
            EditorUtility.SetDirty(component);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("Text updated", ElementInfo(go));
        }

        private static JObject SetRect(JObject args)
        {
            string error;
            GameObject go = ToolHelpers.ResolveGameObject(args, out error);
            if (go == null)
            {
                return ToolResult.Error(error, null, "not_found");
            }
            RectTransform rect = go.GetComponent<RectTransform>();
            if (rect == null)
            {
                return ToolResult.Error("GameObject has no RectTransform: " + go.name, null, "not_rect_transform");
            }
            Undo.RecordObject(rect, "Set UI Rect");
            ApplyRect(rect, args);
            EditorUtility.SetDirty(rect);
            ToolHelpers.MarkSceneDirty();
            return ToolResult.Success("RectTransform updated", ElementInfo(go));
        }

        private static void ApplyRect(RectTransform rect, JObject args)
        {
            if (args == null)
            {
                return;
            }
            Vector2 v;
            if (args["anchoredPosition"] != null && TryVector2(args["anchoredPosition"], out v))
            {
                rect.anchoredPosition = v;
            }
            if (args["sizeDelta"] != null && TryVector2(args["sizeDelta"], out v))
            {
                rect.sizeDelta = v;
            }
            if (args["anchorMin"] != null && TryVector2(args["anchorMin"], out v))
            {
                rect.anchorMin = v;
            }
            if (args["anchorMax"] != null && TryVector2(args["anchorMax"], out v))
            {
                rect.anchorMax = v;
            }
            if (args["pivot"] != null && TryVector2(args["pivot"], out v))
            {
                rect.pivot = v;
            }
        }

        private static JObject GetInfo(JObject args)
        {
            if (args != null && (args["target"] != null || args["path"] != null || args["name"] != null || args["instance_id"] != null))
            {
                string error;
                GameObject go = ToolHelpers.ResolveGameObject(args, out error);
                if (go == null)
                {
                    return ToolResult.Error(error, null, "not_found");
                }
                if (go.GetComponent<Canvas>() != null)
                {
                    JObject canvasData = CanvasInfo(go.GetComponent<Canvas>(), FindType("UnityEngine.UI.CanvasScaler") != null && go.GetComponent(FindType("UnityEngine.UI.CanvasScaler")) != null, FindType("UnityEngine.UI.GraphicRaycaster") != null && go.GetComponent(FindType("UnityEngine.UI.GraphicRaycaster")) != null);
                    canvasData["elements"] = new JArray(go.GetComponentsInChildren<RectTransform>(true).Where(r => r.gameObject != go).Take(100).Select(r => (JToken)r.name));
                    return ToolResult.Success("Canvas info", canvasData);
                }
                return ToolResult.Success("UI element info", ElementInfo(go));
            }
            List<GameObject> all = ToolHelpers.FindSceneGameObjects(true);
            var canvases = new JArray();
            int elementCount = 0;
            for (int i = 0; i < all.Count; i++)
            {
                Canvas canvas = all[i].GetComponent<Canvas>();
                if (canvas == null)
                {
                    continue;
                }
                int elements = canvas.GetComponentsInChildren<RectTransform>(true).Length - 1;
                if (elements < 0)
                {
                    elements = 0;
                }
                elementCount += elements;
                Type scalerType = FindType("UnityEngine.UI.CanvasScaler");
                canvases.Add(new JObject
                {
                    ["path"] = ToolHelpers.GetTransformPath(canvas.transform),
                    ["name"] = canvas.name,
                    ["renderMode"] = canvas.renderMode.ToString(),
                    ["sortingOrder"] = canvas.sortingOrder,
                    ["elementCount"] = elements,
                    ["hasCanvasScaler"] = scalerType != null && canvas.GetComponent(scalerType) != null
                });
            }
            return ToolResult.Success("UI summary", new JObject
            {
                ["uguiAvailable"] = FindType("UnityEngine.UI.Text") != null,
                ["tmpAvailable"] = FindType("TMPro.TextMeshProUGUI") != null,
                ["canvasCount"] = canvases.Count,
                ["elementCount"] = elementCount,
                ["canvases"] = canvases
            });
        }

        private static JObject ElementInfo(GameObject go)
        {
            var data = new JObject
            {
                ["gameObject"] = ToolHelpers.GameObjectSummary(go),
                ["components"] = new JArray(go.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name))
            };
            RectTransform rect = go.GetComponent<RectTransform>();
            if (rect != null)
            {
                data["rect"] = new JObject
                {
                    ["anchorMin"] = new JArray(rect.anchorMin.x, rect.anchorMin.y),
                    ["anchorMax"] = new JArray(rect.anchorMax.x, rect.anchorMax.y),
                    ["pivot"] = new JArray(rect.pivot.x, rect.pivot.y),
                    ["anchoredPosition"] = new JArray(rect.anchoredPosition.x, rect.anchoredPosition.y),
                    ["sizeDelta"] = new JArray(rect.sizeDelta.x, rect.sizeDelta.y)
                };
            }
            Type textType = FindType("UnityEngine.UI.Text");
            Type tmpType = FindType("TMPro.TextMeshProUGUI");
            Component textComp = textType != null ? go.GetComponent(textType) : null;
            if (textComp == null && tmpType != null)
            {
                textComp = go.GetComponent(tmpType);
            }
            if (textComp != null)
            {
                data["textComponent"] = textComp.GetType().Name;
                data["text"] = GetPropertyValue(textComp, "text") as string;
                object fontSize = GetPropertyValue(textComp, "fontSize");
                if (fontSize != null)
                {
                    data["fontSize"] = JToken.FromObject(fontSize);
                }
                object color = GetPropertyValue(textComp, "color");
                if (color is Color)
                {
                    data["color"] = ToolHelpers.ToColorToken((Color)color);
                }
            }
            Type imageType = FindType("UnityEngine.UI.Image");
            if (imageType != null)
            {
                Component image = go.GetComponent(imageType);
                if (image != null)
                {
                    object color = GetPropertyValue(image, "color");
                    if (color is Color)
                    {
                        data["color"] = ToolHelpers.ToColorToken((Color)color);
                    }
                    object sprite = GetPropertyValue(image, "sprite");
                    UnityEngine.Object spriteObj = sprite as UnityEngine.Object;
                    data["sprite"] = spriteObj != null ? AssetDatabase.GetAssetPath(spriteObj) : null;
                }
                Type buttonType = FindType("UnityEngine.UI.Button");
                if (buttonType != null)
                {
                    Component button = go.GetComponent(buttonType);
                    if (button != null)
                    {
                        data["isButton"] = true;
                    }
                }
            }
            return data;
        }

        private static Type FindType(string fullName)
        {
            Assembly[] assemblies = McpCompat.GetLoadedAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    Type type = assemblies[i].GetType(fullName, false);
                    if (type != null)
                    {
                        return type;
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        private static bool TryVector2(JToken token, out Vector2 value)
        {
            value = Vector2.zero;
            if (token == null)
            {
                return false;
            }
            if (token.Type == JTokenType.Array)
            {
                JArray array = (JArray)token;
                if (array.Count >= 2)
                {
                    value = new Vector2(array[0].Value<float>(), array[1].Value<float>());
                    return true;
                }
                return false;
            }
            if (token.Type == JTokenType.Object)
            {
                JObject obj = (JObject)token;
                if (obj["x"] != null && obj["y"] != null)
                {
                    value = new Vector2(obj["x"].Value<float>(), obj["y"].Value<float>());
                    return true;
                }
            }
            return false;
        }

        private static bool SetProperty(object target, string name, object value)
        {
            if (target == null)
            {
                return false;
            }
            PropertyInfo property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property == null || !property.CanWrite)
            {
                return false;
            }
            try
            {
                object converted = ConvertValue(value, property.PropertyType);
                property.SetValue(target, converted, null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static object GetPropertyValue(object target, string name)
        {
            if (target == null)
            {
                return null;
            }
            PropertyInfo property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property == null || !property.CanRead)
            {
                return null;
            }
            try
            {
                return property.GetValue(target, null);
            }
            catch
            {
                return null;
            }
        }

        private static object ConvertValue(object value, Type targetType)
        {
            if (value == null)
            {
                return null;
            }
            if (targetType.IsInstanceOfType(value))
            {
                return value;
            }
            if (targetType.IsEnum && value is string)
            {
                return Enum.Parse(targetType, (string)value, true);
            }
            if (targetType == typeof(float))
            {
                return Convert.ToSingle(value);
            }
            if (targetType == typeof(int))
            {
                return Convert.ToInt32(value);
            }
            return Convert.ChangeType(value, targetType);
        }

        private static Font GetBuiltinFont()
        {
            bool useLegacyRuntime = false;
            try
            {
                string[] parts = Application.unityVersion.Split('.');
                int major, minor;
                if (parts.Length >= 2 && int.TryParse(parts[0], out major) && int.TryParse(parts[1], out minor))
                {
                    useLegacyRuntime = major > 2022 || (major == 2022 && minor >= 2);
                }
            }
            catch
            {
            }
            Font font = null;
            try
            {
                font = Resources.GetBuiltinResource<Font>(useLegacyRuntime ? "LegacyRuntime.ttf" : "Arial.ttf");
            }
            catch
            {
            }
            if (font == null)
            {
                try
                {
                    font = Resources.GetBuiltinResource<Font>(useLegacyRuntime ? "Arial.ttf" : "LegacyRuntime.ttf");
                }
                catch
                {
                }
            }
            return font;
        }
    }
}
