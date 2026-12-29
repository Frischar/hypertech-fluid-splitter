using System;
using System.Collections.Generic;
using System.Diagnostics;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HypertechFluidSplitter
{
    // 「选择配方」弹窗顶上那一排：搜索框、「查找化学配方」、只看加星。
    // 挂在原版弹窗上，只有选配方时露面；别的机器打开这个弹窗时收起来，列表恢复原来的高度。
    internal sealed class RecipeBar : MonoBehaviour
    {
        private const float TOP = 58f;
        private const float HEIGHT = 38f;
        private const float FIELD_X = 36f;       // 两头和下面的表格对齐
        private const float FIELD_W = 348f;
        private const float FIND_X = 396f;
        private const float FIND_W = 220f;
        private const float STAR_X = 628f;
        private const float STAR_W = 56f;
        private const float BORDER = 3f;
        private const float FONT = 18f;
        private const float LIST_DOWN = 39f;     // 列表让出多高
        private const float TYPING_WAIT = 0.15f; // 停手这么久才开始筛
        private const int FRAME_MS = 14;         // 查找时每帧最多占多久

        private static readonly string[] StarShape =
        {
            "....#....", "....#....", "...###...", "#########", ".#######.", "..#####..", "..#####..", ".###.###.", ".#.....#."
        };

        private static Sprite starOn;
        private static Sprite starOff;

        // 只看加了星的。一条加星的都没有时，总是列出全部
        public static bool OnlyStarred => onlyStarred && RecipeBook.Starred.Count > 0;
        private static bool onlyStarred;

        // 上次搜的词，关了弹窗再打开还在
        public static string Search { get; private set; } = "";

        private ChemFinisherUIManager ui;
        private GameObject row;
        private TMP_InputField input;
        private TextMeshProUGUI inputText;
        private TextMeshProUGUI placeholder;
        private TextMeshProUGUI findText;
        private Button findButton;
        private Image starImage;
        private RectTransform list;
        private Vector2 listSize;
        private Vector2 listPos;
        private bool listMoved;
        private float searchAt = -1f;

        private RecipeFinder finder;
        private PlayerStore finderStore;
        private float finderTime;
        private int shownPercent = -1;

        // ---------- 露面、收起 ----------

        public static void Show(ChemFinisherUIManager ui)
        {
            RecipeBar bar = ui.UIPanel.GetComponent<RecipeBar>();
            try
            {
                if (bar == null)
                {
                    bar = ui.UIPanel.AddComponent<RecipeBar>();
                    bar.Build(ui);
                }
                bar.Open();
            }
            catch (Exception e)
            {
                // 这一排出了岔子，弹窗照样能选配方
                ModEntry.Instance?.Log?.Error("recipe bar: " + e);
                bar.Close();
            }
        }

        public static void Hide(ChemFinisherUIManager ui)
        {
            RecipeBar bar = ui != null && ui.UIPanel != null ? ui.UIPanel.GetComponent<RecipeBar>() : null;
            if (bar != null) bar.Close();
        }

        private void Open()
        {
            MatchFonts();
            searchAt = -1f;
            input.SetTextWithoutNotify(Search);
            placeholder.enabled = Search == "";
            placeholder.text = Loc.T("ui_tank_search");
            shownPercent = -1;
            if (finder == null) findText.text = FindLabel();
            ShowOnlyStarred();
            row.SetActive(true);
            if (list == null || listMoved) return;
            listSize = list.sizeDelta;
            listPos = list.anchoredPosition;
            list.sizeDelta = new Vector2(listSize.x, listSize.y - LIST_DOWN);
            list.anchoredPosition = new Vector2(listPos.x, listPos.y - LIST_DOWN * (1f - list.pivot.y));
            listMoved = true;
        }

        private void Close()
        {
            if (searchAt >= 0f) Search = input.text.Trim(); // 刚打完就关了，也记下
            searchAt = -1f;
            if (row != null) row.SetActive(false);
            if (!listMoved) return;
            listMoved = false;
            if (list == null) return;
            list.sizeDelta = listSize;
            list.anchoredPosition = listPos;
        }

        private void OnDestroy() => StopFinder();

        // 原版每一行出来时会按当前语言换字体。现做一行照着换，列表是空的也有得抄
        private void MatchFonts()
        {
            GameObject sample = Instantiate(ui.ChemFinishElementPrefab, ui.LayoutGroup.transform);
            TextMeshProUGUI body = sample.GetComponent<ChemFinishElement>()?.displayTMP;
            TextMeshProUGUI label = sample.GetComponentInChildren<Button>(true)?.GetComponentInChildren<TextMeshProUGUI>(true);
            if (body != null && body.font != null && inputText.font != body.font)
            {
                placeholder.font = body.font;
                inputText.font = body.font;
                input.fontAsset = body.font;
            }
            if (label != null && label.font != null && findText.font != label.font) findText.font = label.font;
            Destroy(sample);
        }

        // ---------- 每帧 ----------

        private void Update()
        {
            if (row == null || !row.activeSelf) return;
            if (!SplitterMachine.IsRecipePopup(ui))
            {
                Close();
                return;
            }
            if (searchAt >= 0f && Time.unscaledTime >= searchAt)
            {
                searchAt = -1f;
                Search = input.text.Trim();
                ShowOnlyStarred();
                SplitterMachine.RefreshRecipePopup(ui, toTop: true);
            }
            if (finder != null) RunFinder();
        }

        private void RunFinder()
        {
            if (PlayerStore.Instance != finderStore)
            {
                StopFinder(); // 换了存档
                return;
            }
            Stopwatch watch = Stopwatch.StartNew();
            bool more = true;
            try
            {
                while (more && watch.ElapsedMilliseconds < FRAME_MS) more = finder.Step();
            }
            catch (Exception e)
            {
                ModEntry.Instance?.Log?.Error("recipe finder: " + e);
                StopFinder();
                return;
            }
            finderTime += (float)watch.Elapsed.TotalSeconds;
            if (more)
            {
                int percent = Mathf.Clamp((int)(finder.Progress * 100f), 0, 99);
                if (percent == shownPercent) return;
                shownPercent = percent;
                findText.text = Loc.T("ui_popup_finding_fmt", percent);
                return;
            }

            RecipeBook.Merge(finder.Recipes);
            ModEntry.Instance?.Log?.Log($"recipe finder: {finder.Boiled} boils, {finderTime:0.0} s, {finder.Recipes.Count} recipes, {finder.Failed} errors"
                + (finder.FirstError == null ? "" : "\n" + finder.FirstError));
            StopFinder();
            // 查完列出全部，新查到的才看得见
            onlyStarred = false;
            ShowOnlyStarred();
            SplitterMachine.RefreshRecipePopup(ui, toTop: true);
        }

        private void StartFinder()
        {
            if (finder != null || PlayerStore.Instance == null) return;
            PlayClick();
            GameItem box = DirectoryMaster.Item("large_bottled_water");
            if (box == null) return;
            if (box is GameItemElement element && element.handler != null) element.handler.gameObject.SetActive(false);
            finder = new RecipeFinder(box, Environment.TickCount);
            finderStore = PlayerStore.Instance;
            finderTime = 0f;
            shownPercent = -1;
            findButton.interactable = false;
        }

        private void StopFinder()
        {
            finder?.Dispose();
            finder = null;
            finderStore = null;
            if (findButton != null) findButton.interactable = true;
            if (findText != null) findText.text = FindLabel();
        }

        // 查过的写着查到几条，再点就是重新查
        private static string FindLabel()
        {
            int count = SplitterRecipes.AvailableFound;
            return count > 0 ? Loc.T("ui_popup_found_fmt", count) : Loc.T("ui_popup_find");
        }

        private void ShowOnlyStarred() => starImage.sprite = StarSprite(OnlyStarred && Search == "");

        private void ToggleOnlyStarred()
        {
            PlayClick();
            if (Search != "" || input.text != "")
            {
                // 正在搜的时候按星：清掉搜索，回到加星的
                input.SetTextWithoutNotify("");
                placeholder.enabled = true;
                Search = "";
                searchAt = -1f;
                onlyStarred = RecipeBook.Starred.Count > 0;
            }
            else onlyStarred = !OnlyStarred && RecipeBook.Starred.Count > 0;
            ShowOnlyStarred();
            SplitterMachine.RefreshRecipePopup(ui, toTop: true);
        }

        // ---------- 给表格用 ----------

        public static void ToggleStar(ChemFinisherUIManager ui, SplitterRecipes.Recipe recipe)
        {
            PlayClick();
            RecipeBook.SetStar(recipe, !RecipeBook.IsStarred(recipe));
            onlyStarred = OnlyStarred; // 最后一颗星去掉了，就回到列全部
            RecipeBar bar = ui.UIPanel.GetComponent<RecipeBar>();
            if (bar != null && bar.starImage != null) bar.ShowOnlyStarred();
            SplitterMachine.RefreshRecipePopup(ui, toTop: false);
        }

        // 现在这种语言用的字体
        public static TMP_FontAsset BodyFont(ChemFinisherUIManager ui)
        {
            RecipeBar bar = ui.UIPanel.GetComponent<RecipeBar>();
            return bar != null && bar.inputText != null ? bar.inputText.font
                : ui.ChemFinishElementPrefab.GetComponentInChildren<TextMeshProUGUI>(true)?.font;
        }

        // ---------- 搭起来 ----------

        private void Build(ChemFinisherUIManager owner)
        {
            ui = owner;
            ScrollRect scroll = ui.LayoutGroup.GetComponentInParent<ScrollRect>(includeInactive: true);
            list = scroll != null ? (RectTransform)scroll.transform : null;

            RectTransform rowRect = NewRect("HfsRecipeBar", ui.UIPanel.transform);
            rowRect.anchorMin = rowRect.anchorMax = rowRect.pivot = new Vector2(0f, 1f);
            rowRect.anchoredPosition = Vector2.zero;
            rowRect.sizeDelta = Vector2.zero;
            row = rowRect.gameObject;

            Button like = ui.ChemFinishElementPrefab.GetComponentInChildren<Button>(true);
            TextMeshProUGUI likeText = like != null ? like.GetComponentInChildren<TextMeshProUGUI>(true) : null;
            TextMeshProUGUI bodyText = ui.ChemFinishElementPrefab.GetComponentInChildren<TextMeshProUGUI>(true);

            BuildField(rowRect, bodyText);

            findButton = NewButton("HfsFind", rowRect, FIND_X, FIND_W, like, StartFinder);
            findText = NewText("Text", findButton.transform, (likeText != null ? likeText : bodyText)?.font, TextAlignmentOptions.Center);
            findText.enableAutoSizing = true;
            findText.fontSizeMin = 10f;
            findText.fontSizeMax = 20f;
            findText.color = likeText != null ? likeText.color : MachineryStyle.Hex("643a3b");
            Fill(findText.rectTransform, 8f, 4f);
            findText.text = Loc.T("ui_popup_find");

            Button starButton = NewButton("HfsOnlyStarred", rowRect, STAR_X, STAR_W, like, ToggleOnlyStarred);
            RectTransform star = NewRect("Star", starButton.transform);
            star.sizeDelta = new Vector2(22f, 22f);
            starImage = star.gameObject.AddComponent<Image>();
            starImage.raycastTarget = false;
        }

        private void BuildField(RectTransform parent, TextMeshProUGUI like)
        {
            RectTransform frame = NewRect("HfsSearch", parent);
            Place(frame, FIELD_X, FIELD_W);
            frame.gameObject.AddComponent<Image>().color = MachineryStyle.Hex("5c5a58");

            RectTransform cavity = NewRect("Cavity", frame);
            Fill(cavity, BORDER, BORDER);
            Image back = cavity.gameObject.AddComponent<Image>();
            back.color = MachineryStyle.Hex("1f1b24");

            RectTransform viewport = NewRect("Viewport", cavity);
            Fill(viewport, 9f, 0f);
            viewport.gameObject.AddComponent<RectMask2D>();
            // 光标铺满打字区，会把点击截走；让这一层不接鼠标，点在字上也能进输入框
            viewport.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;

            placeholder = NewText("Placeholder", viewport, like?.font, TextAlignmentOptions.Left);
            placeholder.color = MachineryStyle.Hex("76706c");
            inputText = NewText("Text", viewport, like?.font, TextAlignmentOptions.Left);
            inputText.color = MachineryStyle.Hex("d5d2bb");
            foreach (TextMeshProUGUI t in new[] { placeholder, inputText })
            {
                Fill(t.rectTransform, 0f, 0f);
                t.richText = false;
            }

            // 先停用再挂组件，等文字接好后再启用，免得输入框在半成品状态下初始化
            cavity.gameObject.SetActive(false);
            input = cavity.gameObject.AddComponent<TMP_InputField>();
            input.targetGraphic = back;
            input.textViewport = viewport;
            input.textComponent = inputText;
            input.placeholder = placeholder;
            input.fontAsset = inputText.font;
            input.pointSize = FONT;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.characterLimit = 20;
            input.richText = false;
            input.customCaretColor = true;
            input.caretColor = MachineryStyle.TAB_TEXT_HOVER;
            input.selectionColor = new Color(0.40f, 0.67f, 0.65f, 0.45f);
            input.transition = Selectable.Transition.None;
            Navigation nav = input.navigation;
            nav.mode = Navigation.Mode.None;
            input.navigation = nav;
            input.onValueChanged.AddListener(_ => searchAt = Time.unscaledTime + TYPING_WAIT);
            cavity.gameObject.SetActive(true);
        }

        private static Button NewButton(string name, Transform parent, float x, float width, Button like, Action onClick)
        {
            RectTransform rt = NewRect(name, parent);
            Place(rt, x, width);
            Image image = rt.gameObject.AddComponent<Image>();
            Button button = AddButton(image, onClick);
            // 长得和「选择」按钮一样
            if (like != null && CopySkin(image, like.targetGraphic as Image)) button.colors = like.colors;
            else image.color = MachineryStyle.Hex("a9aea6");
            return button;
        }

        public static bool CopySkin(Image image, Image skin)
        {
            if (skin == null) return false;
            image.sprite = skin.sprite;
            image.type = skin.type;
            image.color = skin.color;
            image.material = skin.material;
            image.pixelsPerUnitMultiplier = skin.pixelsPerUnitMultiplier;
            return true;
        }

        // on：点哪里算数，不写就是图本身
        public static Button AddButton(Image image, Action onClick, GameObject on = null)
        {
            Button button = (on != null ? on : image.gameObject).AddComponent<Button>();
            button.targetGraphic = image;
            Navigation nav = button.navigation;
            nav.mode = Navigation.Mode.None; // 不然点过以后按空格又会触发一次
            button.navigation = nav;
            button.onClick.AddListener(() => onClick());
            return button;
        }

        public static TextMeshProUGUI NewText(string name, Transform parent, TMP_FontAsset font, TextAlignmentOptions align)
        {
            TextMeshProUGUI t = NewRect(name, parent).gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            t.fontSize = FONT;
            t.alignment = align;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Overflow;
            t.raycastTarget = false;
            return t;
        }

        public static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, worldPositionStays: false);
            return rt;
        }

        private static void Place(RectTransform rt, float x, float width)
        {
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -TOP);
            rt.sizeDelta = new Vector2(width, HEIGHT);
        }

        private static void Fill(RectTransform rt, float padX, float padY)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(padX, padY);
            rt.offsetMax = new Vector2(-padX, -padY);
        }

        private static void PlayClick() => EmporiumAudioPlayer.Instance?.audioButton2?.Play();

        // 像素星：点亮是金色深描边，没点是空心灰边
        public static Sprite StarSprite(bool on)
        {
            Sprite cached = on ? starOn : starOff;
            if (cached != null) return cached;
            Sprite sprite = PixelSprite(StarShape, MachineryStyle.Hex(on ? "d9a64a" : "a9aea6"), MachineryStyle.Hex(on ? "282233" : "78746f"));
            if (on) starOn = sprite;
            else starOff = sprite;
            return sprite;
        }

        // 按字符画成贴图，外面描一圈边
        public static Sprite PixelSprite(string[] shape, Color fill, Color line)
        {
            int width = shape[0].Length + 2, height = shape.Length + 2;
            bool Solid(int x, int y) =>
                y >= 0 && y < shape.Length && x >= 0 && x < shape[y].Length && shape[y][x] == '#';
            var pixels = new List<Color>();
            for (int y = height - 1; y >= 0; y--) // 贴图从最下面一行开始
            {
                for (int x = 0; x < width; x++)
                {
                    bool near = false;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++) near |= Solid(x - 1 + dx, y - 1 + dy);
                    }
                    pixels.Add(Solid(x - 1, y - 1) ? fill : near ? line : Color.clear);
                }
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixels(pixels.ToArray());
            texture.Apply();
            return Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), 1f);
        }
    }
}
