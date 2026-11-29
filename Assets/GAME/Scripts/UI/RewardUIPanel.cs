using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using Game.Combat.Model;
using Game.NonCombat.Reward;
using Game.Reward;
using Game.Core;
using Game.Combat.UI;
using Game.NonCombat.Inventory;

namespace Game.UI
{
    public sealed class RewardUIPanel : MonoBehaviour
    {
        [Header("UI References")]
        [FormerlySerializedAs("rewardPanelRoot")]
        [SerializeField] private GameObject root;
        [SerializeField] private TMP_Text titleText;
        [SerializeField] private TMP_Text resultText;
        [FormerlySerializedAs("contentContainer")]
        [SerializeField] private Transform rewardRowRoot;
        [SerializeField] private Button closeButton;
        [SerializeField] private Button restartButton;
        [SerializeField] private Button titleButton;
        [SerializeField] private Sprite moneyDiskSprite;
        [SerializeField] private Sprite experienceDiskSprite;

        [Header("Legacy / Optional")]
        [SerializeField] private Text titleLegacyText;
        [SerializeField] private Text resultLegacyText;
        [SerializeField] private Text simpleMessageText;
        [SerializeField] private float fieldRewardAutoHideSeconds = 1.5f;
        [SerializeField] private RewardApplier rewardApplier;
        [SerializeField] private FieldRewardToast fieldRewardToast;

        [Header("Combat Result")]
        [SerializeField] private string victoryTitle = "전투 승리";
        [SerializeField] private string defeatTitle = "전투 패배";
        [SerializeField] private string[] victoryRewardLines = { "Gold 100", "Potion 1" };
        [SerializeField] private string[] defeatRewardLines = { "획득 보상 없음" };
        [SerializeField] private bool showResultText = false;
        [SerializeField] private string victoryResultText = "";
        [SerializeField] private string defeatResultText = "";

        public event Action OnClosed;
        public event Action OnRestartRequested;
        public event Action OnTitleRequested;

        public bool IsOpen => _presentationOpen;
        public bool HasActiveCombatResult => _presentationOpen && _pendingResult != null;

        private readonly List<GameObject> _spawnedRows = new();
        private CombatResult _pendingResult;
        private bool _closeButtonBound;
        private Coroutine _fieldRewardRoutine;
        private bool _presentationOpen;
        private bool _closeRaised;
        private bool _choicePending;
        private bool _visualPrepared;
        private bool _entrancePending;
        private Coroutine _entranceRoutine;
        private GameObject _dimmer;
        private GameObject _rewardViewport;
        private CanvasGroup _panelGroup;
        private CanvasGroup _titleGroup;
        private readonly List<TMP_Text> _deviceSummaryRows = new();

        private void Awake()
        {
            if (rewardApplier == null)
                rewardApplier = RewardApplier.Instance;

            if (!_presentationOpen)
                Hide();
        }

        private void OnEnable()
        {
            BindCloseButton();
            BindDefeatButtons();
            StartRewardEntrance();
        }

        private void OnDisable()
        {
            UnbindCloseButton();
            UnbindDefeatButtons();
            StopFieldRewardMessage();
            StopRewardEntrance();
        }

        public void Show(CombatResult result)
        {
            Show(result, RewardGrantResult.Empty, false);
        }

        public void Show(CombatResult result, RewardGrantResult grantResult)
        {
            Show(result, grantResult, true);
        }

        private void Show(CombatResult result, RewardGrantResult grantResult, bool preferGrantResult)
        {
            BindCloseButton();
            BindDefeatButtons();
            StopFieldRewardMessage();
            PrepareCombatPresentation();
            _pendingResult = result;
            _presentationOpen = true;
            _closeRaised = false;
            _choicePending = false;
            ClearRewardRows();

            bool isWin = IsVictory(result);
            bool defeat = IsDefeat(result);
            string[] summary = preferGrantResult && isWin ? BuildDeviceSummary(grantResult) : Array.Empty<string>();
            for (int i = 0; i < _deviceSummaryRows.Count; i++)
                _deviceSummaryRows[i].text = i < summary.Length ? summary[i] : string.Empty;
            bool canRestart = GameFlowController.Instance != null && GameFlowController.Instance.CanRestartDungeon;
            if (closeButton != null) closeButton.gameObject.SetActive(!defeat);
            if (restartButton != null) { restartButton.gameObject.SetActive(defeat); restartButton.interactable = canRestart; }
            if (titleButton != null) { titleButton.gameObject.SetActive(defeat); titleButton.interactable = true; }
            SetText(titleText, titleLegacyText, isWin && _visualPrepared ? "VICTORY" : result != null && result.EscapeSucceeded && _visualPrepared ? "ESCAPED" : isWin ? victoryTitle : defeatTitle);
            SetText(resultText, resultLegacyText, defeat && !canRestart ? "재시작 불가" : showResultText ? BuildResultText(isWin) : string.Empty);

            if (preferGrantResult)
                AddGrantResultRows(isWin, grantResult);
            else
                AddConfiguredRewardRows(isWin);

            if (_rewardViewport != null) _rewardViewport.SetActive(_spawnedRows.Count > 0);
            if (CanToggleOwnRoot())
                root.SetActive(true);
            if (_dimmer != null) _dimmer.SetActive(true);
            _entrancePending = _visualPrepared;
            StartRewardEntrance();
        }

        public void Hide()
        {
            StopFieldRewardMessage();
            StopRewardEntrance();
            _pendingResult = null;
            _presentationOpen = false;
            _closeRaised = true;
            ClearRewardRows();

            if (CanToggleOwnRoot())
                root.SetActive(false);
            if (_dimmer != null) _dimmer.SetActive(false);

            if (simpleMessageText != null)
                simpleMessageText.text = string.Empty;
        }

        public bool TryShowFieldRewardMessage(string message)
        {
            if (string.IsNullOrEmpty(message))
                return false;

            if (_presentationOpen)
                return false;

            if (fieldRewardToast != null)
                return fieldRewardToast.Show(message);

            if (simpleMessageText == null)
                return false;

            StopFieldRewardMessage();

            _fieldRewardRoutine = StartCoroutine(Co_ShowFieldRewardMessage(message));
            return true;
        }

        private void BindCloseButton()
        {
            if (_closeButtonBound || closeButton == null)
                return;

            closeButton.onClick.AddListener(CloseRewardPanel);
            _closeButtonBound = true;
        }

        private void UnbindCloseButton()
        {
            if (!_closeButtonBound || closeButton == null)
            {
                _closeButtonBound = false;
                return;
            }

            closeButton.onClick.RemoveListener(CloseRewardPanel);
            _closeButtonBound = false;
        }

        private void CloseRewardPanel()
        {
            if (!_presentationOpen || _closeRaised || IsDefeat(_pendingResult))
                return;

            _closeRaised = true;
            _presentationOpen = false;
            _pendingResult = null;

            StopFieldRewardMessage();
            StopRewardEntrance();
            ClearRewardRows();
            if (CanToggleOwnRoot())
                root.SetActive(false);
            if (_dimmer != null) _dimmer.SetActive(false);
            if (simpleMessageText != null)
                simpleMessageText.text = string.Empty;

            OnClosed?.Invoke();
        }

        private void BindDefeatButtons()
        {
            if (restartButton != null) { restartButton.onClick.RemoveListener(RequestRestart); restartButton.onClick.AddListener(RequestRestart); }
            if (titleButton != null) { titleButton.onClick.RemoveListener(RequestTitle); titleButton.onClick.AddListener(RequestTitle); }
        }

        private void UnbindDefeatButtons()
        {
            if (restartButton != null) restartButton.onClick.RemoveListener(RequestRestart);
            if (titleButton != null) titleButton.onClick.RemoveListener(RequestTitle);
        }

        private void RequestRestart() => RequestDefeatChoice(OnRestartRequested, true);
        private void RequestTitle() => RequestDefeatChoice(OnTitleRequested, false);

        private void RequestDefeatChoice(Action requested, bool restarting)
        {
            if (!_presentationOpen || _choicePending || !IsDefeat(_pendingResult) || requested == null ||
                (restarting && (GameFlowController.Instance == null || !GameFlowController.Instance.CanRestartDungeon))) return;
            _choicePending = true;
            requested.Invoke();
        }

        public void ReleaseDefeatChoice() => _choicePending = false;

        private static bool IsDefeat(CombatResult result) => result != null && result.EndReason == CombatEndReason.Defeat;

        private void StopFieldRewardMessage()
        {
            if (_fieldRewardRoutine != null)
            {
                StopCoroutine(_fieldRewardRoutine);
                _fieldRewardRoutine = null;
            }

            if (simpleMessageText != null)
                simpleMessageText.text = string.Empty;
        }

        private void AddRewardRow(string text, Sprite icon = null)
        {
            if (rewardRowRoot == null)
            {
                Debug.LogWarning($"{nameof(RewardUIPanel)} rewardRowRoot is not assigned.", this);
                return;
            }

            if (string.IsNullOrEmpty(text))
                return;

            GameObject row = new GameObject(text, typeof(RectTransform));
            row.transform.SetParent(rewardRowRoot, false);

            RectTransform rowRect = row.GetComponent<RectTransform>();
            if (rowRect != null)
                rowRect.sizeDelta = new Vector2(rowRect.sizeDelta.x, 32f);

            if (_visualPrepared)
            {
                LayoutElement element = row.AddComponent<LayoutElement>();
                element.preferredHeight = 54f;
                row.AddComponent<CanvasGroup>();
            }

            TMP_Text rowText = row.AddComponent<TextMeshProUGUI>();
            rowText.text = text;
            rowText.fontSize = _visualPrepared ? 32f : 22f;
            rowText.enableAutoSizing = _visualPrepared;
            if (_visualPrepared) { rowText.fontSizeMin = 16f; rowText.fontSizeMax = 32f; }
            rowText.color = Color.white;
            rowText.alignment = _visualPrepared ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.Center;
            if (_visualPrepared) rowText.margin = new Vector4(62f, 0f, 8f, 0f);
            rowText.raycastTarget = false;
            if (_visualPrepared && icon != null) AddRowIcon(row, icon);

            _spawnedRows.Add(row);
        }

        private void AddConfiguredRewardRows(bool isWin)
        {
            string[] rewardLines = isWin ? victoryRewardLines : defeatRewardLines;
            if (rewardLines == null)
                return;

            for (int i = 0; i < rewardLines.Length; i++)
                AddRewardRow(rewardLines[i]);
        }

        private void AddGrantResultRows(bool isWin, RewardGrantResult grantResult)
        {
            if (!isWin)
            {
                AddConfiguredRewardRows(false);
                return;
            }

            if (grantResult.DuplicateBlocked)
            {
                AddRewardRow("Reward already granted.");
                return;
            }

            bool hasRecipientExperience = false;
            if (grantResult.ExperienceResults != null)
                foreach (var experience in grantResult.ExperienceResults)
                    if (experience.AppliedExperience > 0) { hasRecipientExperience = true; break; }
            if (!grantResult.HasAnyReward && !hasRecipientExperience)
            {
                AddRewardRow("No rewards granted.");
                return;
            }

            if (grantResult.Gold > 0 && !_visualPrepared)
                AddRewardRow($"Gold {grantResult.Gold}", moneyDiskSprite);

            int recipientCount = grantResult.ExperienceResults?.Count ?? 0;
            if (grantResult.HasExplicitExperienceRecipients && grantResult.ExperienceResults != null)
            {
                for (int i = 0; i < grantResult.ExperienceResults.Count; i++)
                {
                    var experience = grantResult.ExperienceResults[i];
                    if (experience.AppliedExperience > 0)
                        if (!_visualPrepared || recipientCount > 1)
                            AddRewardRow($"ALLY {i + 1}  EXP {experience.AppliedExperience}", experienceDiskSprite);
                }
            }
            else if (grantResult.Exp > 0 && !_visualPrepared)
                AddRewardRow($"EXP {grantResult.Exp}", experienceDiskSprite);

            if (!string.IsNullOrEmpty(grantResult.ItemId) && grantResult.ItemCount > 0)
            {
                ItemDefinitionSO item = null;
                InventoryService.Instance?.ItemCatalog?.TryGet(grantResult.ItemId, out item);
                AddRewardRow($"{(item != null && !string.IsNullOrEmpty(item.DisplayName) ? item.DisplayName : grantResult.ItemId)} x{grantResult.ItemCount}", item != null ? item.Icon : null);
            }
            if (grantResult.ExperienceResults != null && (!_visualPrepared || recipientCount > 1))
                for (int i = 0; i < grantResult.ExperienceResults.Count; i++)
                {
                    var experience = grantResult.ExperienceResults[i];
                    if (experience.LevelsGained > 0)
                        AddRewardRow($"ALLY {i + 1}  LV {experience.PreviousLevel} → {experience.ResultingLevel}");
                }
        }

        private static string[] BuildDeviceSummary(RewardGrantResult result)
        {
            if (result.DuplicateBlocked) return new[] { "ALREADY GRANTED" };
            var lines = new List<string>(3);
            if (result.Gold > 0) lines.Add($"GOLD +{result.Gold}");
            long exp = result.Exp;
            int levelUps = 0;
            string levelChange = null;
            if (result.ExperienceResults != null)
            {
                if (result.HasExplicitExperienceRecipients) exp = 0;
                foreach (var recipient in result.ExperienceResults)
                {
                    if (result.HasExplicitExperienceRecipients)
                        exp += Mathf.Max(0, recipient.AppliedExperience);
                    if (recipient.LevelsGained <= 0) continue;
                    levelUps++;
                    levelChange = $"LV {recipient.PreviousLevel} → {recipient.ResultingLevel}";
                }
            }
            if (exp > 0) lines.Add($"EXP +{exp}");
            if (levelUps == 1) lines.Add(levelChange);
            else if (levelUps > 1) lines.Add($"LV UP x{levelUps}");
            if (lines.Count == 0 && !result.HasAnyReward) lines.Add("NO REWARDS");
            return lines.ToArray();
        }

        private static void AddRowIcon(GameObject row, Sprite sprite)
        {
            GameObject icon = new GameObject("RewardIcon", typeof(RectTransform), typeof(Image));
            icon.transform.SetParent(row.transform, false);
            RectTransform rect = (RectTransform)icon.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, .5f);
            rect.anchoredPosition = new Vector2(28f, 0f);
            rect.sizeDelta = new Vector2(48f, 48f);
            Image image = icon.GetComponent<Image>();
            image.sprite = sprite;
            image.preserveAspect = true;
            image.raycastTarget = false;
        }

        private void ClearRewardRows()
        {
            foreach (GameObject row in _spawnedRows)
            {
                if (row == null) continue;
                row.SetActive(false);
                if (Application.isPlaying) Destroy(row);
                else DestroyImmediate(row);
            }
            _spawnedRows.Clear();
        }

        private void PrepareCombatPresentation()
        {
            if (_visualPrepared || !Application.isPlaying || root == null || titleText == null ||
                rewardRowRoot == null || closeButton == null || GetComponentInParent<Canvas>(true) == null)
                return;
            RectTransform panel = root.transform as RectTransform;
            RectTransform rowContent = rewardRowRoot as RectTransform;
            if (panel == null || rowContent == null) return;
            Transform candidate = root.transform.Find("PhoneBackground");
            if (candidate == null || candidate.GetComponent<Image>() == null || candidate.GetComponent<Image>().sprite == null) return;
            _dimmer = new GameObject("RewardDimmer", typeof(RectTransform), typeof(Image));
            RectTransform dim = (RectTransform)_dimmer.transform;
            dim.SetParent(root.transform.parent, false);
            SetAnchors(dim, Vector2.zero, Vector2.one);
            dim.SetAsFirstSibling();
            _dimmer.GetComponent<Image>().color = new Color(0f, 0f, 0f, .68f);
            _dimmer.SetActive(false);
            Transform background = root.transform.Find("PhoneBackground");
            if (!(background is RectTransform phone) || background.GetComponent<Image>() == null ||
                background.GetComponent<Image>().sprite == null)
                return;

            _visualPrepared = true;
            SetAnchors(panel, Vector2.zero, Vector2.one);
            _panelGroup = root.GetComponent<CanvasGroup>() ?? root.AddComponent<CanvasGroup>();
            SetAnchors(phone, new Vector2(.30f, .10f), new Vector2(.30f, .90f));
            Image phoneImage = phone.GetComponent<Image>();
            phoneImage.color = Color.white;
            phoneImage.type = Image.Type.Simple;
            phoneImage.preserveAspect = true;
            AspectRatioFitter phoneAspect = phone.GetComponent<AspectRatioFitter>() ?? phone.gameObject.AddComponent<AspectRatioFitter>();
            phoneAspect.aspectMode = AspectRatioFitter.AspectMode.HeightControlsWidth;
            phoneAspect.aspectRatio = 189f / 314f;
            phone.SetAsFirstSibling();
            GameObject screenObject = new GameObject("RewardDeviceScreen", typeof(RectTransform), typeof(Image));
            RectTransform screen = (RectTransform)screenObject.transform;
            screen.SetParent(phone, false);
            SetAnchors(screen, new Vector2(.05f, .30f), new Vector2(.95f, .76f));
            Image screenImage = screenObject.GetComponent<Image>();
            screenImage.color = new Color(0f, 0f, 0f, .35f);
            screenImage.raycastTarget = false;
            for (int i = 0; i < 3; i++)
            {
                GameObject lineObject = new GameObject($"RewardDeviceLine{i + 1}", typeof(RectTransform), typeof(TextMeshProUGUI));
                RectTransform lineRect = (RectTransform)lineObject.transform;
                lineRect.SetParent(screen, false);
                float top = .96f - i * .155f;
                SetAnchors(lineRect, new Vector2(.07f, top - .105f), new Vector2(.93f, top));
                TMP_Text line = lineObject.GetComponent<TMP_Text>();
                line.font = titleText.font;
                line.fontSize = 28f;
                line.enableAutoSizing = true;
                line.fontSizeMin = 10f;
                line.fontSizeMax = 28f;
                line.color = new Color(.65f, 1f, .65f);
                line.alignment = TextAlignmentOptions.MidlineLeft;
                line.raycastTarget = false;
                line.text = string.Empty;
                _deviceSummaryRows.Add(line);
            }

            titleText.rectTransform.SetParent(phone, false);
            SetAnchors(titleText.rectTransform, new Vector2(.08f, .80f), new Vector2(.92f, .96f));
            titleText.fontSize = 50f; titleText.enableAutoSizing = true;
            titleText.fontSizeMin = 16f; titleText.fontSizeMax = 50f;
            titleText.alignment = TextAlignmentOptions.Center;
            titleText.color = new Color32(25, 25, 25, 255);
            titleText.raycastTarget = false;
            _titleGroup = titleText.GetComponent<CanvasGroup>() ?? titleText.gameObject.AddComponent<CanvasGroup>();
            if (resultText != null) SetAnchors(resultText.rectTransform, new Vector2(.54f, .69f), new Vector2(.93f, .76f));

            GameObject viewportObject = new GameObject("RewardViewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
            _rewardViewport = viewportObject;
            RectTransform viewport = (RectTransform)viewportObject.transform;
            viewport.SetParent(panel, false);
            SetAnchors(viewport, new Vector2(.53f, .27f), new Vector2(.94f, .72f));
            viewportObject.GetComponent<Image>().color = new Color(0f, 0f, 0f, .4f);
            rowContent.SetParent(viewport, false);
            rowContent.anchorMin = new Vector2(0f, 1f); rowContent.anchorMax = Vector2.one;
            rowContent.pivot = new Vector2(.5f, 1f); rowContent.anchoredPosition = Vector2.zero;
            rowContent.sizeDelta = Vector2.zero;
            VerticalLayoutGroup layout = rowContent.GetComponent<VerticalLayoutGroup>();
            if (layout != null)
            {
                layout.padding = new RectOffset(8, 8, 8, 8); layout.spacing = 8;
                layout.childForceExpandWidth = true; layout.childForceExpandHeight = false;
                layout.childControlWidth = true; layout.childControlHeight = true;
            }
            ContentSizeFitter fitter = rowContent.GetComponent<ContentSizeFitter>() ?? rowContent.gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            ScrollRect scroll = viewportObject.GetComponent<ScrollRect>();
            scroll.viewport = viewport; scroll.content = rowContent; scroll.horizontal = false; scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;

            closeButton.transform.SetParent(phone, false);
            SetAnchors((RectTransform)closeButton.transform, new Vector2(.38f, .085f), new Vector2(.62f, .225f));
            TMP_Text closeLabel = closeButton.GetComponentInChildren<TMP_Text>(true);
            if (closeLabel != null) closeLabel.gameObject.SetActive(false);
            Text legacyCloseLabel = closeButton.GetComponentInChildren<Text>(true);
            if (legacyCloseLabel != null) legacyCloseLabel.gameObject.SetActive(false);
            if (restartButton != null) SetAnchors((RectTransform)restartButton.transform, new Vector2(.53f, .11f), new Vector2(.72f, .20f));
            if (titleButton != null) SetAnchors((RectTransform)titleButton.transform, new Vector2(.75f, .11f), new Vector2(.94f, .20f));
            StyleButtonLabel(restartButton);
            StyleButtonLabel(titleButton);
            PrepareConfirmHover();
            GameObject hintObject = new GameObject("ConfirmHint", typeof(RectTransform), typeof(TextMeshProUGUI));
            hintObject.transform.SetParent(closeButton.transform, false);
            RectTransform hintRect = (RectTransform)hintObject.transform;
            hintRect.anchorMin = hintRect.anchorMax = new Vector2(.5f, 0f);
            hintRect.pivot = new Vector2(.5f, 1f);
            hintRect.anchoredPosition = new Vector2(0f, -12f);
            hintRect.sizeDelta = new Vector2(260f, 32f);
            TMP_Text hint = hintObject.GetComponent<TMP_Text>();
            hint.text = "CLICK TO CONTINUE";
            hint.fontSize = 20f;
            hint.alignment = TextAlignmentOptions.Center;
            hint.color = new Color32(30, 30, 30, 255);
            hint.raycastTarget = false;
        }


        private static void StyleButtonLabel(Button button)
        {
            if (button == null) return;
            TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                label.fontSize = 36f; label.enableAutoSizing = true;
                label.fontSizeMin = 18f; label.fontSizeMax = 36f;
                label.alignment = TextAlignmentOptions.Center;
            }
            Text legacy = button.GetComponentInChildren<Text>(true);
            if (legacy != null)
            {
                legacy.fontSize = 36; legacy.resizeTextForBestFit = true;
                legacy.resizeTextMinSize = 18; legacy.resizeTextMaxSize = 36;
                legacy.alignment = TextAnchor.MiddleCenter;
            }
        }

        private static void SetAnchors(RectTransform rect, Vector2 min, Vector2 max)
        {
            rect.anchorMin = min; rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            rect.localScale = Vector3.one;
        }

        private void PrepareConfirmHover()
        {
            Image input = closeButton.GetComponent<Image>();
            if (input == null || closeButton.GetComponent<CombatHoverPresentation>() != null) return;
            GameObject visualObject = new GameObject("RewardButtonVisual", typeof(RectTransform), typeof(Image));
            RectTransform visual = (RectTransform)visualObject.transform;
            visual.SetParent(closeButton.transform, false);
            SetAnchors(visual, Vector2.zero, Vector2.one);
            Image graphic = visualObject.GetComponent<Image>();
            graphic.sprite = input.sprite; graphic.type = input.type;
            graphic.color = new Color(.25f, .8f, 1f, .22f); graphic.raycastTarget = false;
            input.color = Color.clear; input.raycastTarget = true;
            closeButton.targetGraphic = graphic;
            closeButton.gameObject.AddComponent<CombatHoverPresentation>().Configure(visual, 1.08f, 0f);
        }

        private void StartRewardEntrance()
        {
            if (!_entrancePending || !isActiveAndEnabled || _panelGroup == null) return;
            _entrancePending = false;
            if (_entranceRoutine != null) StopCoroutine(_entranceRoutine);
            _entranceRoutine = StartCoroutine(AnimateRewardEntrance());
        }

        private IEnumerator AnimateRewardEntrance()
        {
            RectTransform panel = (RectTransform)root.transform;
            _panelGroup.alpha = 0f;
            _titleGroup.alpha = 0f;
            foreach (GameObject row in _spawnedRows)
                if (row != null && row.TryGetComponent(out CanvasGroup group)) group.alpha = 0f;
            float elapsed = 0f;
            while (elapsed < .55f)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / .3f);
                _panelGroup.alpha = t; panel.localScale = Vector3.one * Mathf.Lerp(.94f, 1f, t);
                yield return null;
            }
            _titleGroup.alpha = 1f;
            foreach (GameObject row in _spawnedRows)
            {
                if (row != null && row.TryGetComponent(out CanvasGroup group)) group.alpha = 1f;
                yield return new WaitForSecondsRealtime(.1f);
            }
            panel.localScale = Vector3.one; _panelGroup.alpha = 1f;
            _entranceRoutine = null;
        }

        private void StopRewardEntrance()
        {
            _entrancePending = false;
            if (_entranceRoutine != null) StopCoroutine(_entranceRoutine);
            _entranceRoutine = null;
            if (!_visualPrepared) return;
            if (_panelGroup != null) _panelGroup.alpha = 1f;
            if (_titleGroup != null) _titleGroup.alpha = 1f;
            if (root != null) root.transform.localScale = Vector3.one;
            foreach (GameObject row in _spawnedRows)
                if (row != null && row.TryGetComponent(out CanvasGroup group)) group.alpha = 1f;
        }

        private void ApplyReward(CombatResult result)
        {
            // Legacy compatibility hook. Reward granting is owned by RewardService/RewardFlow.
        }

        private string BuildResultText(bool isWin) => isWin ? victoryResultText : defeatResultText;

        private static bool IsVictory(CombatResult result)
        {
            if (result == null) return false;
            return result.EndReason != CombatEndReason.None ? result.EndReason == CombatEndReason.Victory : result.IsWin;
        }

        private static void SetText(TMP_Text tmpText, Text legacyText, string value)
        {
            if (tmpText != null) tmpText.text = value;
            if (legacyText != null) legacyText.text = value;
        }

        private IEnumerator Co_ShowFieldRewardMessage(string message)
        {
            simpleMessageText.text = message;
            if (CanToggleOwnRoot()) root.SetActive(true);
            yield return new WaitForSeconds(Mathf.Max(0.1f, fieldRewardAutoHideSeconds));
            simpleMessageText.text = string.Empty;
            if (_pendingResult == null && CanToggleOwnRoot()) root.SetActive(false);
            _fieldRewardRoutine = null;
        }

        private bool CanToggleOwnRoot()
        {
            if (root == null) return false;
            GameUIRootController roots = FindFirstObjectByType<GameUIRootController>(FindObjectsInactive.Include);
            return roots == null || !roots.IsGlobalRoot(root);
        }
    }
}
