// Card Vault - an Inscryption map node that stores up to 3 cards between runs.
// Store cards from your deck at one Card Vault, take them back at the next one (same run or a later run).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using DiskCardGame;
using InscryptionAPI.Nodes;
using InscryptionAPI.Saves;
using Pixelplacement;
using UnityEngine;

namespace CardVault
{
    [BepInPlugin(GUID, NAME, VERSION)]
    [BepInDependency("cyantist.inscryption.api", BepInDependency.DependencyFlags.HardDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string GUID = "claude.inscryption.cardvault";
        public const string NAME = "Card Vault";
        public const string VERSION = "1.2.2";

        internal static ManualLogSource Log;
        internal static ConfigEntry<int> VaultSize;
        internal static ConfigEntry<int> MinDeckSize;
        internal static ConfigEntry<float> WindowScale;
        internal static ConfigEntry<bool> ClassicWindow;

        private void Awake()
        {
            Log = Logger;
            VaultSize = Config.Bind("General", "Vault Size", 3,
                "How many cards the vault can hold.");
            MinDeckSize = Config.Bind("General", "Minimum Deck Size", 4,
                "You can't store a card if your deck would drop below this many cards.");
            WindowScale = Config.Bind("General", "Window Scale", 1f,
                "Makes the vault window bigger or smaller (1 = normal).");
            ClassicWindow = Config.Bind("General", "Classic Window", false,
                "Use the old pop-up window instead of the in-game table with cards, slot and stone.");

            NewNodeManager.New<VaultSequencer>(
                GUID, NAME,
                GenerationType.SpecialEvent | GenerationType.SpecialCardChoice,
                NodeIcon.MakeFrames(),
                null, null, null, null, null, null);

            Log.LogInfo("Card Vault map node registered.");
        }
    }

    // ---------------------------------------------------------------- saved data

    [Serializable]
    public class StoredCard
    {
        public string name;
        public List<CardModificationInfo> mods = new List<CardModificationInfo>();
    }

    [Serializable]
    public class VaultContents
    {
        public List<StoredCard> cards = new List<StoredCard>();
    }

    internal static class Vault
    {
        private const string Key = "VaultContents";

        // Returns false if saved data exists but could not be read (so we never overwrite it).
        public static bool TryLoad(out List<StoredCard> cards)
        {
            cards = new List<StoredCard>();
            string json = ModdedSaveManager.SaveData.GetValue(Plugin.GUID, Key);
            if (string.IsNullOrEmpty(json))
                return true;
            try
            {
                VaultContents contents = SaveManager.FromJSON<VaultContents>(json);
                if (contents != null && contents.cards != null)
                    cards = contents.cards;
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Could not read the saved vault: " + e);
                return false;
            }
        }

        public static void Save(List<StoredCard> cards)
        {
            VaultContents contents = new VaultContents { cards = cards };
            ModdedSaveManager.SaveData.SetValue(Plugin.GUID, Key, SaveManager.ToJSON(contents));
        }
    }

    // ---------------------------------------------------------------- the node

    public class VaultSequencer : CustomNodeSequencer
    {
        private bool open;
        private bool finished;
        private bool loadFailed;
        private List<StoredCard> vault = new List<StoredCard>();
        private readonly List<CardInfo> vaultPreview = new List<CardInfo>();
        private Action pending;
        private string message = "";
        private Vector2 deckScroll;
        private Vector2 vaultScroll;
        private bool prevCursorVisible;
        private CursorLockMode prevCursorLock;

        public override IEnumerator DoCustomSequence(CustomSpecialNodeData node)
        {
            loadFailed = !Vault.TryLoad(out vault);
            message = loadFailed
                ? "The vault's saved data could not be read, so storing is turned off this time."
                : "";

            if (!loadFailed && !Plugin.ClassicWindow.Value)
            {
                tableFailed = false;
                yield return Guard(TableSequence());
                if (!tableFailed)
                {
                    SaveManager.SaveToFile(false);
                    yield break;
                }
                CleanUpTable();
                message = "The vault had trouble on the table, so here it is as a window instead.";
                yield return new WaitForSeconds(0.3f);
            }

            yield return WindowSequence();
        }

        // ------------------------------------------------------------ in-game table version

        private bool tableFailed;
        private CardRemoveSequencer removeSeq;
        private CardSingleChoicesSequencer choiceSeq;
        private SelectCardFromDeckSlot slot;
        private ConfirmStoneButton stone;
        private CardPile pile;
        private GamepadGridControl grid;
        private GameObject cardPrefab;
        private readonly List<SelectableCard> spawned = new List<SelectableCard>();

        // Runs a coroutine (and everything it waits on) step by step, so any error is caught
        // and the vault can fall back to the window instead of getting stuck.
        private IEnumerator Guard(IEnumerator routine)
        {
            Stack<IEnumerator> stack = new Stack<IEnumerator>();
            stack.Push(routine);
            while (stack.Count > 0)
            {
                IEnumerator top = stack.Peek();
                object current;
                try
                {
                    if (!top.MoveNext())
                    {
                        stack.Pop();
                        continue;
                    }
                    current = top.Current;
                }
                catch (Exception e)
                {
                    tableFailed = true;
                    Plugin.Log.LogError("In-game vault failed, switching to the window: " + e);
                    yield break;
                }
                IEnumerator nested = current as IEnumerator;
                if (nested != null)
                    stack.Push(nested);
                else
                    yield return current;
            }
        }

        private static object GetField(Type type, string name, object target)
        {
            FieldInfo f = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f == null)
                throw new MissingFieldException(type.Name, name);
            object value = f.GetValue(target);
            if (value == null)
                throw new NullReferenceException("Table piece missing: " + type.Name + "." + name);
            return value;
        }

        private void FindTablePieces()
        {
            SpecialNodeHandler handler = Singleton<SpecialNodeHandler>.Instance;
            removeSeq = (CardRemoveSequencer)GetField(typeof(SpecialNodeHandler), "cardRemoveSequencer", handler);
            choiceSeq = (CardSingleChoicesSequencer)GetField(typeof(SpecialNodeHandler), "cardChoiceSequencer", handler);
            slot = (SelectCardFromDeckSlot)GetField(typeof(CardRemoveSequencer), "sacrificeSlot", removeSeq);
            stone = (ConfirmStoneButton)GetField(typeof(CardRemoveSequencer), "confirmStone", removeSeq);
            pile = (CardPile)GetField(typeof(CardChoicesSequencer), "deckPile", removeSeq);
            grid = (GamepadGridControl)GetField(typeof(CardChoicesSequencer), "gamepadGrid", removeSeq);
            cardPrefab = (GameObject)GetField(typeof(CardChoicesSequencer), "selectableCardPrefab", choiceSeq);
        }

        private static IEnumerator Say(string text)
        {
            yield return Singleton<TextDisplayer>.Instance.ShowUntilInput(text, -0.65f, 0.4f, Emotion.Neutral,
                TextDisplayer.LetterAnimation.WavyJitter, DialogueEvent.Speaker.Single, null, true);
        }

        private List<CardInfo> StorableCards()
        {
            List<CardInfo> list = new List<CardInfo>();
            foreach (CardInfo card in Deck.Cards)
                if (CanEverStore(card))
                    list.Add(card);
            return list;
        }

        private bool CanStoreMore()
        {
            return vault.Count < Plugin.VaultSize.Value
                && Deck.Cards.Count > Plugin.MinDeckSize.Value
                && StorableCards().Count > 0;
        }

        // One table: the chest's cards lie in a row (click one to take it back), the slab takes a card
        // from your deck, and the stone locks the slab's card in the chest - or, with the slab empty, leaves.
        private const float RowSpacing = 1.5f;
        private const float RowDistance = 2.2f;
        private Transform slotHome;
        private Vector3 slotHomeLocalPos;
        private Quaternion slotHomeLocalRot;
        private float tableY;
        private SelectableCard[] rowSlots = new SelectableCard[0];
        private readonly Dictionary<SelectableCard, StoredCard> rowEntries = new Dictionary<SelectableCard, StoredCard>();
        private bool choosing;

        private IEnumerator TableSequence()
        {
            FindTablePieces();
            spawned.Clear();
            rowEntries.Clear();
            rowSlots = new SelectableCard[Mathf.Max(1, Plugin.VaultSize.Value)];
            choosing = false;

            slot.Disable();
            ShowSlab();
            Singleton<TableRuleBook>.Instance.SetOnBoard(true);
            ViewManager views = Singleton<ViewManager>.Instance;
            views.Controller.SwitchToControlMode(ViewController.ControlMode.CardMerging, false);
            views.Controller.LockState = ViewLockState.Locked;
            yield return new WaitForSeconds(0.3f);

            yield return Say("You came upon an old chest, bound in iron and half-buried in the moss.");
            yield return pile.SpawnCards(Deck.Cards.Count, 0.5f);
            views.SwitchToView(View.CardMergeSlots, false, false);
            yield return new WaitForSeconds(0.2f);

            int shown = 0;
            foreach (StoredCard entry in new List<StoredCard>(vault))
            {
                if (SpawnRowCard(entry) != null)
                {
                    shown++;
                    yield return new WaitForSeconds(0.15f);
                }
            }
            if (shown > 0)
            {
                yield return new WaitForSeconds(0.3f);
                yield return Say("Inside lay the creatures you had left behind. Take back any you wish.");
            }
            if (CanStoreMore())
                yield return Say("Lay a creature on the slab and press the stone to lock it in the chest. Press the stone with the slab empty to move on.");
            else
                yield return Say("Press the stone when you are ready to move on.");

            SetRowEnabled(true);
            while (true)
            {
                if (CanStoreMore())
                    EnableSlab();
                else
                    DisableSlab();
                grid.enabled = true;
                stone.Enter();

                yield return stone.WaitUntilConfirmation();
                grid.enabled = false;

                if (slot.Card == null)
                    break; // empty slab: leave

                CardInfo chosen = slot.Card.Info;
                if (!Deck.Cards.Contains(chosen) || vault.Count >= Plugin.VaultSize.Value)
                    break;

                DisableSlab();
                StoredCard stored = StoreInfo(chosen);
                slot.FlyOffCard();
                yield return new WaitForSeconds(0.45f);
                SelectableCard rowCard = SpawnRowCard(stored);
                if (rowCard != null)
                    rowCard.SetEnabled(!choosing);
                stone.Exit();
                yield return new WaitForSeconds(0.35f);
            }

            SetRowEnabled(false);
            DisableSlab();
            stone.Exit();
            yield return Say("You closed the lid and moved on.");

            for (int i = 0; i < rowSlots.Length; i++)
            {
                SelectableCard card = rowSlots[i];
                rowSlots[i] = null;
                if (card == null)
                    continue;
                Tween.Position(card.transform, card.transform.position + Vector3.forward * 20f, 0.5f, 0f,
                    Tween.EaseInOut, Tween.LoopType.None, null, null, true);
                UnityEngine.Object.Destroy(card.gameObject, 0.6f);
                spawned.Remove(card);
            }
            rowEntries.Clear();
            yield return pile.DestroyCards(0.5f);
            yield return new WaitForSeconds(0.4f);
            stone.SetStoneInactive();
            RestoreSlab();
        }

        // The slab sits on the ritual stone inside the sacrifice stone circle. We keep the circle hidden, and a hidden
        // ritual stone is sunk under the table - so move the slab out and lift it to the height reward cards lie at.
        private void ShowSlab()
        {
            slotHome = slot.transform.parent;
            slotHomeLocalPos = slot.transform.localPosition;
            slotHomeLocalRot = slot.transform.localRotation;
            tableY = choiceSeq.transform.TransformPoint(new Vector3(0f, 5.01f, 0f)).y;
            Plugin.Log.LogInfo(string.Format("Heights: slab {0:F2}, reward cards {1:F2}, deck pile {2:F2}, stone {3:F2}",
                slot.transform.position.y, tableY, pile.transform.position.y, stone.transform.position.y));

            // Hang the slab on this node's own object: it never animates. (The stone's parent sinks and rises
            // with the stone, which dragged the slab and its card under the table.)
            Animator stoneAnim = stone.transform.parent != null ? stone.transform.parent.GetComponent<Animator>() : null;
            Plugin.Log.LogInfo("Slab was at " + PathOf(slot.transform) + "; stone parent " + PathOf(stone.transform.parent)
                + (stoneAnim != null ? " (animated)" : "") + "; vault object " + PathOf(transform));
            slot.transform.SetParent(transform, true);
            if (!slot.gameObject.activeSelf)
                slot.gameObject.SetActive(true);
            if (Mathf.Abs(slot.transform.position.y - tableY) > 0.05f)
            {
                Vector3 p = slot.transform.position;
                p.y = tableY;
                slot.transform.position = p;
                Plugin.Log.LogInfo(string.Format("Moved the slab to table height {0:F2}.", tableY));
            }
        }

        private void RestoreSlab()
        {
            if (slot == null || slotHome == null)
                return;
            if (slot.transform.parent != slotHome)
                slot.transform.SetParent(slotHome, false);
            slot.transform.localPosition = slotHomeLocalPos;
            slot.transform.localRotation = slotHomeLocalRot;
        }

        private static string PathOf(Transform t)
        {
            if (t == null)
                return "(none)";
            string path = t.name;
            while (t.parent != null)
            {
                t = t.parent;
                path = t.name + "/" + path;
            }
            return path;
        }

        private void EnableSlab()
        {
            slot.RevealAndEnable();
            slot.ClearDelegates();
            slot.CursorSelectStarted = (Action<MainInputInteractable>)Delegate.Combine(
                slot.CursorSelectStarted, new Action<MainInputInteractable>(OnSlotSelected));
            slot.backOutInputPressed = null;
            slot.backOutInputPressed = (Action)Delegate.Combine(slot.backOutInputPressed, new Action(() =>
            {
                if (slot.Enabled)
                    OnSlotSelected(slot);
            }));
        }

        private void DisableSlab()
        {
            slot.ClearDelegates();
            slot.backOutInputPressed = null;
            slot.Disable();
        }

        private Vector3 RowPosition(int index)
        {
            float offset = (index - (rowSlots.Length - 1) / 2f) * RowSpacing;
            Vector3 p = slot.transform.position + Vector3.forward * RowDistance + Vector3.right * offset;
            p.y = tableY;
            return p;
        }

        private SelectableCard SpawnRowCard(StoredCard entry)
        {
            int index = Array.IndexOf(rowSlots, null);
            if (index < 0)
                return null;
            CardInfo display = BuildCard(entry);
            if (display == null)
                return null; // its mod isn't loaded - it stays in the chest

            GameObject go = UnityEngine.Object.Instantiate(cardPrefab);
            go.transform.SetParent(transform, true);
            go.SetActive(true);
            SelectableCard card = go.GetComponent<SelectableCard>();
            card.Initialize(display, null, null, false, null);
            card.SetEnabled(false);
            Collider col = card.GetComponent<Collider>();
            if (col != null)
                col.enabled = true;
            card.CursorSelectEnded = (Action<MainInputInteractable>)Delegate.Combine(
                card.CursorSelectEnded, new Action<MainInputInteractable>(OnRowCardClicked));

            Vector3 target = RowPosition(index);
            go.transform.position = target + Vector3.forward * 5f + new Vector3(UnityEngine.Random.value - 0.5f, 0f, 0f);
            Tween.Position(go.transform, target, 0.3f, 0f, Tween.EaseInOut, Tween.LoopType.None, null, null, true);

            rowSlots[index] = card;
            rowEntries[card] = entry;
            spawned.Add(card);
            Plugin.Log.LogInfo(string.Format("Chest row card {0} in spot {1} at {2}", entry.name, index, target));
            return card;
        }

        private void SetRowEnabled(bool enabled)
        {
            foreach (SelectableCard card in rowSlots)
                if (card != null)
                    card.SetEnabled(enabled);
        }

        // Click a card in the chest row to take it back into the deck.
        private void OnRowCardClicked(MainInputInteractable target)
        {
            SelectableCard card = target as SelectableCard;
            if (card == null || choosing || !rowEntries.ContainsKey(card))
                return;
            StoredCard entry = rowEntries[card];
            try
            {
                AddStoredToDeck(entry);
                vault.Remove(entry);
                Vault.Save(vault);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Could not take back " + entry.name + ": " + e);
                return;
            }

            rowEntries.Remove(card);
            int index = Array.IndexOf(rowSlots, card);
            if (index >= 0)
                rowSlots[index] = null;
            card.SetEnabled(false);
            card.ClearDelegates();
            StartCoroutine(SendToDeck(card));

            if (CanStoreMore() && !slot.Enabled && slot.Card == null)
                EnableSlab();
        }

        private IEnumerator SendToDeck(SelectableCard card)
        {
            pile.MoveCardToPile(card, true, 0f, 0.7f);
            yield return new WaitForSeconds(0.35f);
            if (card != null)
                pile.AddToPile(card.transform);
            spawned.Remove(card);
        }

        private void OnSlotSelected(MainInputInteractable target)
        {
            choosing = true;
            SetRowEnabled(false);
            grid.enabled = false;
            slot.SetEnabled(false);
            slot.ShowState(HighlightedInteractable.State.NonInteractable, false, 0.15f);
            stone.Exit();
            slot.SelectFromCards(StorableCards(), OnSelectionEnded, true);
        }

        private void OnSelectionEnded()
        {
            choosing = false;
            grid.enabled = true;
            slot.SetShown(true, false);
            slot.ShowState(HighlightedInteractable.State.Interactable, false, 0.15f);
            Singleton<ViewManager>.Instance.SwitchToView(View.CardMergeSlots, false, true);
            SetRowEnabled(true);
            stone.Enter();
            StartCoroutine(SettleSlabCard());
        }

        // Safety net: once the slab has placed the chosen card, make sure it is visible and on top of the table.
        private IEnumerator SettleSlabCard()
        {
            yield return new WaitForSeconds(0.6f);
            if (slot == null || slot.Card == null)
                yield break;
            Transform t = slot.Card.transform;
            Plugin.Log.LogInfo(string.Format("Slab card {0}: height {1:F2} (table {2:F2}), visible {3}, under {4}",
                slot.Card.Info.name, t.position.y, tableY, slot.Card.gameObject.activeInHierarchy, PathOf(t)));
            if (!slot.Card.gameObject.activeInHierarchy)
            {
                t.SetParent(transform, true);
                slot.Card.gameObject.SetActive(true);
            }
            if (t.position.y < tableY)
            {
                Vector3 p = t.position;
                p.y = tableY + 0.02f;
                Tween.Position(t, p, 0.15f, 0f, Tween.EaseOut, Tween.LoopType.None, null, null, true);
                Plugin.Log.LogInfo("Lifted the slab card back onto the table.");
            }
        }

        private StoredCard StoreInfo(CardInfo card)
        {
            StoredCard stored = new StoredCard { name = card.name };
            if (card.Mods != null)
                stored.mods.AddRange(card.Mods);
            Deck.RemoveCard(card);
            vault.Add(stored);
            Vault.Save(vault);
            Plugin.Log.LogInfo("Stored " + card.name + " (" + stored.mods.Count + " changes).");
            return stored;
        }

        private void AddStoredToDeck(StoredCard stored)
        {
            CardInfo fresh = CardLoader.GetCardByName(stored.name);
            DeckInfo deck = Deck;
            CardInfo added = deck.AddCard(fresh);
            if (added == null || !deck.Cards.Contains(added))
                added = deck.Cards[deck.Cards.Count - 1];
            if (stored.mods != null)
                foreach (CardModificationInfo mod in stored.mods)
                    deck.ModifyCard(added, mod);
            Plugin.Log.LogInfo("Returned " + stored.name + " to the deck.");
        }

        // Best-effort reset if the table version failed part-way.
        private void CleanUpTable()
        {
            try { if (grid != null) grid.enabled = false; } catch { }
            try { if (slot != null) { DisableSlab(); slot.DestroyCard(); } } catch { }
            try { RestoreSlab(); } catch { }
            try { if (stone != null) { stone.Exit(); stone.SetStoneInactive(); } } catch { }
            try { if (pile != null) pile.DestroyCardsImmediate(); } catch { }
            foreach (SelectableCard card in spawned)
                try { if (card != null) UnityEngine.Object.Destroy(card.gameObject); } catch { }
            spawned.Clear();
            rowEntries.Clear();
            rowSlots = new SelectableCard[0];
            try { Singleton<TextDisplayer>.Instance.Clear(); } catch { }
        }

        // ------------------------------------------------------------ window version (fallback / classic)

        private IEnumerator WindowSequence()
        {
            RebuildPreview();
            deckScroll = Vector2.zero;
            vaultScroll = Vector2.zero;
            pending = null;
            finished = false;

            prevCursorVisible = Cursor.visible;
            prevCursorLock = Cursor.lockState;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
            open = true;

            yield return new WaitUntil(() => finished);

            open = false;
            Cursor.visible = prevCursorVisible;
            Cursor.lockState = prevCursorLock;
            SaveManager.SaveToFile(false);
            yield return new WaitForSeconds(0.2f);
        }

        private static DeckInfo Deck
        {
            get { return RunState.Run.playerDeck; }
        }

        private static bool CanEverStore(CardInfo card)
        {
            // Leshy's talking story cards must stay in the deck.
            return card != null && !string.IsNullOrEmpty(card.name) && !card.name.Contains("_Talking");
        }

        private void RebuildPreview()
        {
            vaultPreview.Clear();
            foreach (StoredCard stored in vault)
                vaultPreview.Add(BuildCard(stored));
        }

        private static CardInfo BuildCard(StoredCard stored)
        {
            try
            {
                CardInfo card = CardLoader.GetCardByName(stored.name);
                if (card == null)
                    return null;
                if (stored.mods != null)
                    card.Mods.AddRange(stored.mods);
                return card;
            }
            catch
            {
                return null;
            }
        }

        private void Store(CardInfo card)
        {
            if (loadFailed || vault.Count >= Plugin.VaultSize.Value)
                return;
            if (Deck.Cards.Count <= Plugin.MinDeckSize.Value || !Deck.Cards.Contains(card))
                return;

            StoredCard stored = new StoredCard { name = card.name };
            if (card.Mods != null)
                stored.mods.AddRange(card.Mods);

            Deck.RemoveCard(card);
            vault.Add(stored);
            Vault.Save(vault);
            RebuildPreview();
            message = card.DisplayedNameLocalized + " was put in the vault.";
            Plugin.Log.LogInfo("Stored " + card.name + " (" + stored.mods.Count + " changes).");
        }

        private void Withdraw(int index)
        {
            if (index < 0 || index >= vault.Count)
                return;
            StoredCard stored = vault[index];
            CardInfo fresh = CardLoader.GetCardByName(stored.name);
            if (fresh == null)
                return;

            DeckInfo deck = Deck;
            CardInfo added = deck.AddCard(fresh);
            if (added == null || !deck.Cards.Contains(added))
                added = deck.Cards[deck.Cards.Count - 1];
            if (stored.mods != null)
                foreach (CardModificationInfo mod in stored.mods)
                    deck.ModifyCard(added, mod);

            vault.RemoveAt(index);
            Vault.Save(vault);
            RebuildPreview();
            message = added.DisplayedNameLocalized + " went back into your deck.";
            Plugin.Log.LogInfo("Withdrew " + stored.name + ".");
        }

        // ------------------------------------------------------------ window

        private GUIStyle panel, row, title, label, small, button, bigButton;
        private Texture2D panelTex, rowTex;

        private void EnsureStyles()
        {
            if (panel != null)
                return;
            Color cream = new Color(0.94f, 0.89f, 0.76f);
            panelTex = Solid(new Color(0.11f, 0.08f, 0.06f, 0.97f));
            rowTex = Solid(new Color(0.20f, 0.15f, 0.11f, 1f));

            panel = new GUIStyle(GUI.skin.box);
            panel.normal.background = panelTex;
            row = new GUIStyle(GUI.skin.box);
            row.normal.background = rowTex;
            row.margin = new RectOffset(2, 2, 3, 3);
            row.padding = new RectOffset(8, 8, 6, 6);

            title = new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold };
            title.normal.textColor = cream;
            label = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, wordWrap = true };
            label.normal.textColor = cream;
            small = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true };
            small.normal.textColor = new Color(0.82f, 0.77f, 0.66f);
            button = new GUIStyle(GUI.skin.button) { fontSize = 17 };
            bigButton = new GUIStyle(GUI.skin.button) { fontSize = 22, fontStyle = FontStyle.Bold };
        }

        private static Texture2D Solid(Color c)
        {
            Texture2D t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private void OnGUI()
        {
            if (!open)
                return;

            // Apply clicks between frames so the window layout never changes mid-draw.
            if (Event.current.type == EventType.Layout && pending != null)
            {
                Action act = pending;
                pending = null;
                try { act(); }
                catch (Exception e) { Plugin.Log.LogError(e); message = "Something went wrong: " + e.Message; }
            }

            EnsureStyles();
            GUI.depth = -1000;
            Matrix4x4 oldMatrix = GUI.matrix;
            float scale = Mathf.Max(0.6f, Screen.height / 1080f) * Mathf.Clamp(Plugin.WindowScale.Value, 0.5f, 2f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            float w = Screen.width / scale;
            float h = Screen.height / scale;
            float winW = Mathf.Min(1180f, w - 40f);
            float winH = Mathf.Min(760f, h - 40f);
            Rect win = new Rect((w - winW) / 2f, (h - winH) / 2f, winW, winH);
            GUI.Box(win, GUIContent.none, panel);

            int size = Plugin.VaultSize.Value;
            int min = Plugin.MinDeckSize.Value;
            List<CardInfo> deckCards = Deck.Cards;

            GUILayout.BeginArea(new Rect(win.x + 20f, win.y + 14f, win.width - 40f, win.height - 28f));
            GUILayout.Label("Card Vault", title);
            GUILayout.Label("Put up to " + size + " cards from your deck in the vault. They stay here between runs - take them back the next time you find a Card Vault.", small);
            if (message.Length > 0)
                GUILayout.Label(message, label);
            GUILayout.Space(6f);

            GUILayout.BeginHorizontal();

            // Left: what's in the vault
            GUILayout.BeginVertical(GUILayout.Width((winW - 60f) * 0.45f));
            GUILayout.Label("In the vault (" + vault.Count + "/" + size + ")", label);
            vaultScroll = GUILayout.BeginScrollView(vaultScroll);
            if (vault.Count == 0)
                GUILayout.Label("The vault is empty.", small);
            for (int i = 0; i < vault.Count; i++)
            {
                int index = i;
                CardInfo preview = i < vaultPreview.Count ? vaultPreview[i] : null;
                if (preview == null)
                    MissingRow(vault[i].name);
                else
                    CardRow(preview, "Take back", true, () => Withdraw(index));
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.Space(16f);

            // Right: the current deck
            GUILayout.BeginVertical();
            GUILayout.Label("Your deck (" + deckCards.Count + " cards)", label);
            string why = null;
            if (loadFailed) why = "Storing is off: saved vault data couldn't be read.";
            else if (vault.Count >= size) why = "The vault is full.";
            else if (deckCards.Count <= min) why = "Your deck needs at least " + min + " cards.";
            if (why != null)
                GUILayout.Label(why, small);
            deckScroll = GUILayout.BeginScrollView(deckScroll);
            for (int i = 0; i < deckCards.Count; i++)
            {
                CardInfo card = deckCards[i];
                bool allowed = why == null && CanEverStore(card);
                string text = CanEverStore(card) ? "Store" : "Can't store";
                CardRow(card, text, allowed, () => Store(card));
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            if (GUILayout.Button("Leave the vault", bigButton, GUILayout.Height(48f)))
                pending = () => finished = true;
            GUILayout.EndArea();

            GUI.matrix = oldMatrix;
        }

        private void CardRow(CardInfo card, string buttonText, bool enabled, Action onClick)
        {
            GUILayout.BeginHorizontal(row, GUILayout.MinHeight(74f));
            Rect pic = GUILayoutUtility.GetRect(76f, 62f, GUILayout.Width(76f), GUILayout.Height(62f));
            DrawPortrait(pic, card);
            GUILayout.Space(8f);
            GUILayout.BeginVertical();
            GUILayout.Label(card.DisplayedNameLocalized, label);
            GUILayout.Label(StatsText(card), small);
            string sigils = SigilText(card);
            if (sigils.Length > 0)
                GUILayout.Label(sigils, small);
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            bool wasEnabled = GUI.enabled;
            GUI.enabled = enabled;
            if (GUILayout.Button(buttonText, button, GUILayout.Width(118f), GUILayout.Height(40f)))
                pending = onClick;
            GUI.enabled = wasEnabled;
            GUILayout.EndHorizontal();
        }

        private void MissingRow(string name)
        {
            GUILayout.BeginHorizontal(row, GUILayout.MinHeight(56f));
            GUILayout.Label(name + " - this card's mod isn't loaded, so it stays in the vault.", small);
            GUILayout.EndHorizontal();
        }

        private static void DrawPortrait(Rect area, CardInfo card)
        {
            Sprite sprite = card.portraitTex;
            if (sprite == null || sprite.texture == null)
                return;
            Texture2D tex = sprite.texture;
            Rect src;
            try { src = sprite.textureRect; }
            catch { src = sprite.rect; }
            if (src.width <= 0f || src.height <= 0f)
                return;
            float fit = Mathf.Min(area.width / src.width, area.height / src.height);
            float dw = src.width * fit;
            float dh = src.height * fit;
            Rect dest = new Rect(area.x + (area.width - dw) / 2f, area.y + (area.height - dh) / 2f, dw, dh);
            Rect uv = new Rect(src.x / tex.width, src.y / tex.height, src.width / tex.width, src.height / tex.height);
            GUI.DrawTextureWithTexCoords(dest, tex, uv);
        }

        private static string StatsText(CardInfo card)
        {
            List<string> costs = new List<string>();
            if (card.BloodCost > 0) costs.Add(card.BloodCost + " blood");
            if (card.BonesCost > 0) costs.Add(card.BonesCost + " bones");
            if (card.EnergyCost > 0) costs.Add(card.EnergyCost + " energy");
            if (card.GemsCost != null && card.GemsCost.Count > 0)
            {
                List<string> gems = new List<string>();
                foreach (GemType gem in card.GemsCost) gems.Add(gem.ToString());
                costs.Add(string.Join("/", gems.ToArray()) + " gem");
            }
            string cost = costs.Count > 0 ? string.Join(", ", costs.ToArray()) : "free";
            return "Attack " + card.Attack + "   Health " + card.Health + "   Cost: " + cost;
        }

        private static string SigilText(CardInfo card)
        {
            List<string> names = new List<string>();
            List<Ability> abilities = card.Abilities;
            if (abilities == null)
                return "";
            foreach (Ability ability in abilities)
            {
                string n = null;
                try
                {
                    AbilityInfo info = AbilitiesUtil.GetInfo(ability);
                    if (info != null) n = info.rulebookName;
                }
                catch { }
                names.Add(string.IsNullOrEmpty(n) ? ability.ToString() : n);
            }
            return names.Count > 0 ? "Sigils: " + string.Join(", ", names.ToArray()) : "";
        }
    }

    // ---------------------------------------------------------------- map icon

    internal static class NodeIcon
    {
        private const int Size = 49;
        private static readonly Color Ink = new Color(0.17f, 0.12f, 0.08f, 1f);

        // Four slightly different hand-drawn chest frames, like the game's shaky map icons.
        public static List<Texture2D> MakeFrames()
        {
            List<Texture2D> frames = new List<Texture2D>();
            for (int f = 0; f < 4; f++)
                frames.Add(DrawChest(f));
            return frames;
        }

        private static Texture2D DrawChest(int frame)
        {
            Color[] px = new Color[Size * Size];
            for (int i = 0; i < px.Length; i++) px[i] = new Color(0f, 0f, 0f, 0f);
            System.Random rng = new System.Random(4242 + frame * 131);

            Func<int, int, Vector2> P = (x, y) => new Vector2(x + rng.Next(-1, 2), y + rng.Next(-1, 2));

            // Body
            Vector2 bl = P(8, 9), br = P(40, 9), tr = P(40, 27), tl = P(8, 27);
            Poly(px, bl, br, tr, tl, bl);
            // Lid (curved top)
            Poly(px, tl, P(10, 32), P(15, 35), P(24, 37), P(33, 35), P(38, 32), tr);
            // Iron straps
            Poly(px, P(15, 9), P(15, 34));
            Poly(px, P(33, 9), P(33, 34));
            // Lock with keyhole
            for (int x = 21; x <= 27; x++)
                for (int y = 19; y <= 27; y++)
                    Plot(px, x, y);
            Clear(px, 24, 22); Clear(px, 24, 23); Clear(px, 24, 24); Clear(px, 23, 24); Clear(px, 25, 24);

            Texture2D tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.SetPixels(px);
            tex.Apply();
            tex.name = "cardvault_node_" + frame;
            return tex;
        }

        private static void Poly(Color[] px, params Vector2[] pts)
        {
            for (int i = 0; i + 1 < pts.Length; i++)
                Line(px, pts[i], pts[i + 1]);
        }

        private static void Line(Color[] px, Vector2 a, Vector2 b)
        {
            int steps = Mathf.CeilToInt(Vector2.Distance(a, b) * 2f) + 1;
            for (int s = 0; s <= steps; s++)
            {
                Vector2 p = Vector2.Lerp(a, b, s / (float)steps);
                int x = Mathf.RoundToInt(p.x), y = Mathf.RoundToInt(p.y);
                Plot(px, x, y);
                Plot(px, x + 1, y);
                Plot(px, x, y + 1);
            }
        }

        private static void Plot(Color[] px, int x, int y)
        {
            if (x >= 0 && y >= 0 && x < Size && y < Size)
                px[y * Size + x] = Ink;
        }

        private static void Clear(Color[] px, int x, int y)
        {
            if (x >= 0 && y >= 0 && x < Size && y < Size)
                px[y * Size + x] = new Color(0f, 0f, 0f, 0f);
        }
    }
}
