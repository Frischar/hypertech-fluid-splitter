using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HypertechFluidSplitter
{
    // 「选择配方」弹窗里的大表格：一行四格，每格从上到下是名字、成品图、勾叉、原料、能做多少。
    internal static class RecipeGrid
    {
        private const int COLUMNS = 4;
        private const float CARD_W = 156f;
        private const float CARD_H = 158f;
        private const float GAP = 8f;
        private const float PAD = 6f;          // 名字和数量离格子两边多远
        private const float NAME_Y = 15f;      // 下面几个都是中心离格子顶边多远
        private const float ICON_Y = 55f;
        private const float MARK_Y = 92f;
        private const float NEED_Y = 118.5f;
        private const float AMOUNT_Y = 145f;
        private const float NAME_FONT = 15f;
        private const float AMOUNT_FONT = 14f;
        private const float FONT_MIN = 8.5f;
        private const float NEED_FONT = 11.5f;
        private const float NEED_FONT_MIN = 9.5f;
        private const float NEED_W = 146f;
        private const float NEED_LINE = 1.13f; // 原料折成两行时的行距，按字号算
        private const float ICON_W = 72f;
        private const float ICON_H = 54f;
        private const float ICON_ZOOM = 2.8f;  // 小图最多放大几倍
        private const float ICON_FADED = 0.43f;
        private const float MARK_PIXEL = 2.2f;
        private const float STAR = 22f;
        private const float STAR_HIT = 32f;    // 星能点到的范围
        private const float STAR_RIGHT = 16f;
        private const float STAR_Y = 38f;
        private const float FRAME = 2.4f;      // 正在用的那格，金框多粗

        private const string BOTTLES = "Items/water_container3";

        private static readonly string[] TickShape =
        {
            "........#", ".......##", "#.....##.", "##...##..", ".##.##...", "..###....", "...#....."
        };

        private static readonly string[] CrossShape =
        {
            "##...##", ".##.##.", "..###..", "..###..", ".##.##.", "##...##"
        };

        private static readonly Color Ink = MachineryStyle.Hex("4e464b");
        private static readonly Color Good = MachineryStyle.Hex("4a7042");
        private static readonly Color Bad = MachineryStyle.Hex("8e3838");
        private static readonly Color Gold = MachineryStyle.Hex("d9a64a");

        private static Sprite tick;
        private static Sprite cross;

        // 每种液体的成品图，由几层贴图叠起来
        private static readonly Dictionary<string, List<ItemSpriteModifier>> icons =
            new Dictionary<string, List<ItemSpriteModifier>>();

        public static void Fill(ChemFinisherUIManager ui, List<SplitterMachine.PopupEntry> entries, Action<string> onClick)
        {
            Transform list = ui.LayoutGroup.transform;
            // 原版列表每行之间自己会空一点，格子之间差的那些补在每行上边
            float above = GAP - (ui.LayoutGroup.GetComponent<VerticalLayoutGroup>()?.spacing ?? 0f);
            TMP_FontAsset font = RecipeBar.BodyFont(ui);
            RectTransform row = null;
            for (int i = 0; i < entries.Count; i++)
            {
                int column = i % COLUMNS;
                if (column == 0)
                {
                    row = RecipeBar.NewRect("HfsRecipeRow", list);
                    row.sizeDelta = new Vector2(COLUMNS * CARD_W + (COLUMNS - 1) * GAP, CARD_H + above);
                }
                AddCard(ui, row, new Vector2(column * (CARD_W + GAP), above), entries[i], font, onClick);
            }
        }

        private static void AddCard(ChemFinisherUIManager ui, Transform row, Vector2 at, SplitterMachine.PopupEntry entry,
            TMP_FontAsset font, Action<string> onClick)
        {
            RectTransform card = RecipeBar.NewRect("HfsRecipeCard", row);
            card.anchorMin = card.anchorMax = card.pivot = new Vector2(0f, 1f);
            card.anchoredPosition = new Vector2(at.x, -at.y);
            card.sizeDelta = new Vector2(CARD_W, CARD_H);

            // 底子和原版列表的一行一样，整格都能点
            Image back = card.gameObject.AddComponent<Image>();
            if (!RecipeBar.CopySkin(back, ui.ChemFinishElementPrefab.GetComponent<Image>())) back.color = MachineryStyle.Hex("a9aea6");
            string id = entry.Id;
            Button button = RecipeBar.AddButton(back, () => onClick(id));
            Button like = ui.ChemFinishElementPrefab.GetComponentInChildren<Button>(true);
            if (like != null) button.colors = like.colors;

            bool recipe = entry.Recipe != null;
            AddLine(card, font, entry.Title, NAME_Y, NAME_FONT, Ink);
            AddIcon(card, entry.Product, faded: recipe && !entry.Ready);
            if (recipe)
            {
                Image mark = AddImage(card, "HfsMark", MARK_Y, entry.Ready
                    ? tick != null ? tick : tick = RecipeBar.PixelSprite(TickShape, Good, Color.clear)
                    : cross != null ? cross : cross = RecipeBar.PixelSprite(CrossShape, Bad, Color.clear));
                mark.rectTransform.sizeDelta = mark.sprite.rect.size * MARK_PIXEL;
            }
            AddNeeds(card, font, entry.Detail);
            AddLine(card, font, entry.Status, AMOUNT_Y, AMOUNT_FONT, recipe && !entry.Ready ? Bad : Ink);
            if (entry.Selected) AddFrame(card);
            if (recipe) AddStar(card, ui, entry.Recipe);
        }

        // ---------- 文字 ----------

        // 单独一行字：放不下就缩小，缩到头还放不下就省略
        private static void AddLine(RectTransform card, TMP_FontAsset font, string text, float y, float size, Color color)
        {
            TextMeshProUGUI t = AddText(card, font, y, size, color);
            t.rectTransform.sizeDelta = new Vector2(CARD_W - PAD * 2f, size * 1.9f);
            t.fontStyle = FontStyles.Bold;
            t.enableAutoSizing = true;
            t.fontSizeMin = FONT_MIN;
            t.fontSizeMax = size;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.text = text;
        }

        // 原料：只在加号后面折行，最多两行；两行也放不下就缩小
        private static void AddNeeds(RectTransform card, TMP_FontAsset font, string detail)
        {
            TextMeshProUGUI t = AddText(card, font, NEED_Y, NEED_FONT, Ink);
            t.rectTransform.sizeDelta = new Vector2(NEED_W, NEED_FONT * 3f);
            string[] parts = detail.Split('\n')[0].Trim().Split(new[] { " + " }, StringSplitOptions.None);

            var widths = new Dictionary<string, float>();
            float Width(string s)
            {
                if (!widths.TryGetValue(s, out float w)) widths[s] = w = t.GetPreferredValues(s).x / NEED_FONT;
                return w;
            }

            float size = NEED_FONT;
            List<string> lines;
            while (true)
            {
                lines = new List<string> { parts[0] };
                foreach (string part in parts.Skip(1))
                {
                    string longer = lines[lines.Count - 1] + " + " + part;
                    if (Width(longer) * size <= NEED_W) lines[lines.Count - 1] = longer;
                    else
                    {
                        lines[lines.Count - 1] += " +";
                        lines.Add(part);
                    }
                }
                if (size <= NEED_FONT_MIN || (lines.Count <= 2 && lines.All(l => Width(l) * size <= NEED_W))) break;
                size -= 0.5f;
            }
            t.fontSize = size;
            t.text = (lines.Count > 1 ? "<line-height=" + (size * NEED_LINE).ToString("0.##", CultureInfo.InvariantCulture) + ">" : "")
                + string.Join("\n", lines);
        }

        private static TextMeshProUGUI AddText(RectTransform card, TMP_FontAsset font, float y, float size, Color color)
        {
            TextMeshProUGUI t = RecipeBar.NewText("HfsText", card, font, TextAlignmentOptions.Center);
            FromTop(t.rectTransform, y);
            t.fontSize = size;
            t.color = color;
            return t;
        }

        // ---------- 星、金框 ----------

        private static void AddStar(RectTransform card, ChemFinisherUIManager ui, SplitterRecipes.Recipe recipe)
        {
            RectTransform hit = RecipeBar.NewRect("HfsStar", card);
            hit.anchorMin = hit.anchorMax = new Vector2(1f, 1f);
            hit.anchoredPosition = new Vector2(-STAR_RIGHT, -STAR_Y);
            hit.sizeDelta = new Vector2(STAR_HIT, STAR_HIT);
            hit.gameObject.AddComponent<Image>().color = Color.clear;

            RectTransform star = RecipeBar.NewRect("Star", hit);
            star.sizeDelta = new Vector2(STAR, STAR);
            Image image = star.gameObject.AddComponent<Image>();
            image.sprite = RecipeBar.StarSprite(RecipeBook.IsStarred(recipe));
            RecipeBar.AddButton(image, () => RecipeBar.ToggleStar(ui, recipe), hit.gameObject);
        }

        private static void AddFrame(RectTransform card)
        {
            foreach (Vector2 side in new[] { Vector2.up, Vector2.down, Vector2.left, Vector2.right })
            {
                RectTransform bar = RecipeBar.NewRect("HfsFrame", card);
                Vector2 middle = new Vector2(0.5f, 0.5f) + side * 0.5f;
                bool flat = side.x == 0f;
                bar.anchorMin = new Vector2(flat ? 0f : middle.x, flat ? middle.y : 0f);
                bar.anchorMax = new Vector2(flat ? 1f : middle.x, flat ? middle.y : 1f);
                bar.pivot = middle;
                bar.sizeDelta = flat ? new Vector2(0f, FRAME) : new Vector2(FRAME, 0f);
                Image image = bar.gameObject.AddComponent<Image>();
                image.color = Gold;
                image.raycastTarget = false;
            }
        }

        // ---------- 成品图 ----------

        private static void AddIcon(RectTransform card, string liquidId, bool faded)
        {
            List<ItemSpriteModifier> layers = IconOf(liquidId);
            if (layers.Count == 0) return;
            Vector2 size = layers[0].sprite.rect.size;
            float zoom = Mathf.Min(ICON_ZOOM, ICON_W / size.x, ICON_H / size.y);

            RectTransform icon = RecipeBar.NewRect("HfsIcon", card);
            FromTop(icon, ICON_Y);
            icon.sizeDelta = size;
            icon.localScale = new Vector3(zoom, zoom, 1f);
            if (faded) icon.gameObject.AddComponent<CanvasGroup>().alpha = ICON_FADED;

            foreach (ItemSpriteModifier layer in layers)
            {
                // 摆法和游戏画物品时一样：从左上角算起，可以转、可以翻
                RectTransform rt = RecipeBar.NewRect("Layer", icon);
                int turn = (layer.orientation % 4 + 4) % 4;
                float side = layer.isFlipped ? 1f : 0f;
                rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(turn == 1 || turn == 2 ? 1f - side : side, turn < 2 ? 1f : 0f);
                rt.localScale = new Vector3(layer.isFlipped ? -1f : 1f, 1f, 1f);
                rt.localEulerAngles = new Vector3(0f, 0f, 90f * turn);
                rt.anchoredPosition = layer.position;
                rt.sizeDelta = layer.sprite.rect.size;
                Image image = rt.gameObject.AddComponent<Image>();
                image.sprite = layer.sprite;
                image.color = layer.color;
                image.raycastTarget = false;
            }
        }

        private static List<ItemSpriteModifier> IconOf(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId)) return new List<ItemSpriteModifier>();
            if (icons.TryGetValue(liquidId, out List<ItemSpriteModifier> icon) && icon.All(l => l.sprite != null)) return icon;
            return icons[liquidId] = GoodsIcon(liquidId) ?? BottleIcon(liquidId);
        }

        // 能压成药片、装成针剂之类的，用那样成品的图。对照表是精制机的配方，别的模组加的也在里面
        private static List<ItemSpriteModifier> GoodsIcon(string liquidId)
        {
            foreach (ChemFinisherRecipe r in ChemFinisherRecipe.chemFinisherRecipes.ToList())
            {
                if (r == null || r.activeIngredientId != liquidId || !DirectoryMaster.Has<GameItem>(r.identifier)) continue;
                GameItem item = null;
                try
                {
                    item = DirectoryMaster.Item(r.identifier);
                    if (!(item is GameItemElement goods)) continue;
                    goods.handler.gameObject.SetActive(false);
                    goods.ValidatePartialSprite();
                    Sprite sprite = goods.background.image.sprite;
                    if (sprite == null || sprite == RenderHandler.unknownSprite) continue;
                    var layers = new List<ItemSpriteModifier> { new ItemSpriteModifier(sprite, Vector2.zero) };
                    List<ItemSpriteModifier> more = goods.getItemSpriteModifierForItemFunc?.Invoke(goods);
                    if (more != null) layers.AddRange(more.Where(l => l.sprite != null).OrderBy(l => l.priority));
                    return layers;
                }
                catch (Exception e)
                {
                    ModEntry.Instance?.Log?.Error("recipe icon " + r.identifier + ": " + e);
                }
                finally
                {
                    item?.Destroy();
                }
            }
            return null;
        }

        // 其余的用小瓶子，装满这种液体的颜色
        private static List<ItemSpriteModifier> BottleIcon(string liquidId)
        {
            string color = Liquid.LiquidDict.TryGetValue(liquidId, out Liquid liquid) && !string.IsNullOrEmpty(liquid?.color)
                ? liquid.color : "67aaa5";
            return new[]
            {
                new ItemSpriteModifier(RenderHandler.TryLoadFromAtlas(BOTTLES, "mini"), Vector2.zero),
                new ItemSpriteModifier(RenderHandler.TryLoadFromAtlas(BOTTLES, "mini_" + Liquid.GetColorBase(color) + "_100"),
                    Vector2.zero, color: MetaHelper.HexToColor(color)),
                new ItemSpriteModifier(RenderHandler.TryLoadFromAtlas(BOTTLES, "mini_hl_100"), Vector2.zero)
            }.Where(l => l.sprite != null).ToList();
        }

        private static Image AddImage(RectTransform card, string name, float y, Sprite sprite)
        {
            RectTransform rt = RecipeBar.NewRect(name, card);
            FromTop(rt, y);
            Image image = rt.gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.raycastTarget = false;
            return image;
        }

        // 左右居中，中心离格子顶边 y
        private static void FromTop(RectTransform rt, float y)
        {
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, -y);
        }
    }
}
