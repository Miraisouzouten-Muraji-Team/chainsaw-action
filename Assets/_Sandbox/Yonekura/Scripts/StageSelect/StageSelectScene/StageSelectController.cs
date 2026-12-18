using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using System.Collections;
using UnityEngine.SceneManagement;

/// <summary>
/// ステージセレクトのカード移動、入力、シーン遷移を管理する。
/// </summary>
public class StageSelectController : MonoBehaviour
{
    [Header("ステージデータ")]
    [Tooltip("ステージ情報を管理するアセットです。")]
    [SerializeField] private StageDatabase stageDatabase;

    [Header("シーントランジション")]
    [SerializeField] private TransitionManager transitionManager;
    [SerializeField] private TransitionManager.TransitionType transitionType;

    [Header("カード")]
    [SerializeField] private StageCardView previousCard;
    [SerializeField] private StageCardView currentCard;
    [SerializeField] private StageCardView nextCard;
    [SerializeField] private StageCardView additionalCard;
    [SerializeField] private int currentIndex = 0;

    [Header("矢印")]
    [SerializeField] private Transform leftArrow;
    [SerializeField] private Transform rightArrow;

    [Header("カード配置")]
    [SerializeField] private float cardSpacing = 600f;
    [SerializeField] private float cardScale = 1f;
    [SerializeField] private float sideCardScale = 0.65f;

    [Header("アニメーション")]
    [SerializeField, Min(0.05f)]
    private float slideDuration = 0.3f;

    [SerializeField, Min(1f)]
    private float centerPeakScaleMultiplier = 1.12f;

    [SerializeField, Min(0f)]
    private float centerScaleDownDuration = 0.15f;

    [SerializeField, Range(1f, 2f)]
    private float arrowScaleMultiplier = 1.3f;

    [SerializeField, Min(0.01f)]
    private float arrowAnimationDuration = 0.12f;

    [Header("Input Actions")]
    [Tooltip("左右移動に使用するNavigateアクションを設定します。")]
    [SerializeField]
    private InputActionReference navigateAction;

    [Tooltip("決定に使用するSubmitアクションを設定します。")]
    [SerializeField]
    private InputActionReference submitAction;

    [Tooltip("戻る操作に使用するCancelアクションを設定します。")]
    [SerializeField]
    private InputActionReference cancelAction;

    [Header("入力")]
    [Tooltip("スティックを倒したと判定する入力値のしきい値です。")]
    [SerializeField, Range(0.1f, 1f)]
    private float stickThreshold = 0.7f;

    [Tooltip("入力解除と判定する入力値のしきい値です。")]
    [SerializeField, Range(0f, 0.5f)]
    private float resetThreshold = 0.3f;

    [Header("連続入力")]
    [Tooltip("長押ししてから連続移動を開始するまでの時間です。")]
    [SerializeField, Min(0f)]
    private float holdStartDelay = 0.35f;

    [Tooltip("連続移動するときの入力間隔です。")]
    [SerializeField, Min(0.01f)]
    private float repeatInterval = 0.15f;

    [Header("長押し加速")]
    [Tooltip("長押し時に使用するスライド速度の最大倍率です。")]
    [SerializeField, Range(1f, 5f)]
    private float holdMaxSpeedMultiplier = 2.5f;

    [Header("ロックメッセージ")]
    [SerializeField] private TMP_Text lockMessageText;

    [Header("ページインジケーター")]
    [SerializeField] private AreaPageIndicator pageIndicator;

    [Header("インジケーター開始タイミング")]
    [SerializeField] private float infoStartDelay = 0f;
    [SerializeField] private float pageStartDelay = 0f;

    [Header("カードワープ")]
    [SerializeField]
    private StageWarpController stageWarpController;

    [Header("カメラ遷移")]
    [SerializeField]
    private StageCameraTransitionController cameraTransitionController;

    [Header("エリア・シーン名表示")]
    [SerializeField] private StageInfoTransition stageInfoTransition;

    [Header("Cubemapプレビュー")]
    [SerializeField]
    private CubemapPreviewController cubemapPreviewController;

    [Header("SE設定")]
    [SerializeField] private StageSelectSEController seController;

    private Vector3 leftArrowBaseScale;
    private Vector3 rightArrowBaseScale;

    // 現在押されている方向。左は-1、右は1、未入力は0。
    private int heldDirection;

    // 長押しと連続入力の時間管理。
    private float repeatTimer;

    // スティックが入力状態に入っているか。
    private bool isStickEngaged;

    // 長押し判定後に移動した回数。
    private int holdSlideCount;

    // 長押しによる連続入力中かどうか。
    private bool isHoldRepeating;

    // 現在のカード移動に使用する時間。
    private float currentSlideDuration;

    // 現在実行中のカード移動アニメーション。
    private Sequence cardSlideSequence;

    // 現在実行中の移動方向。
    private int activeSlideDirection;

    // 4枚のカードをまとめて管理する。
    private StageCardView[] cards;

    // 各カードに現在割り当てているステージ番号。
    private int[] cardStageIndices;

    // 現在の移動先。
    private int targetIndex;

    // カード移動中やワープ演出中の入力制御。
    private bool isAnimating;

    // ステージのシーンを読み込み中かどうか。
    private bool isLoadingScene;

    // ステージ決定後、すべての入力をロックする。
    private bool isSelectionConfirmed;

    private RectTransform previousRect;
    private RectTransform currentRect;
    private RectTransform nextRect;

    /// <summary>
    /// Input Actionsを有効化する。
    /// </summary>
    private void OnEnable()
    {
        EnableInputActions();
    }

    /// <summary>
    /// Input Actionsを無効化する。
    /// </summary>
    private void OnDisable()
    {
        DisableInputActions();
    }

    /// <summary>
    /// Input Actionsを有効化する。
    /// </summary>
    private void EnableInputActions()
    {
        if (navigateAction != null)
            navigateAction.action.Enable();

        if (submitAction != null)
            submitAction.action.Enable();

        if (cancelAction != null)
            cancelAction.action.Enable();
    }

    /// <summary>
    /// Input Actionsを無効化する。
    /// </summary>
    private void DisableInputActions()
    {
        if (navigateAction != null)
            navigateAction.action.Disable();

        if (submitAction != null)
            submitAction.action.Disable();

        if (cancelAction != null)
            cancelAction.action.Disable();
    }

    /// <summary>
    /// StageDatabaseからステージのシーン名を取得する。
    /// </summary>
    public string[] GetStageSceneNames()
    {
        if (stageDatabase == null ||
            stageDatabase.Areas == null)
        {
            Debug.LogError("StageDatabaseが設定されていません。");
            return null;
        }

        StageAreaData[] areas = stageDatabase.Areas;
        string[] sceneNames = new string[areas.Length];

        for (int i = 0; i < areas.Length; i++)
        {
            sceneNames[i] = areas[i].sceneName;
        }

        return sceneNames;
    }

    // 各エリアのシーン名を取得する。
    private string[] GetSceneNames()
    {
        string[] sceneNames = new string[stageDatabase.Areas.Length];

        for (int i = 0; i < stageDatabase.Areas.Length; i++)
            sceneNames[i] = stageDatabase.Areas[i].sceneName;

        return sceneNames;
    }

    /// <summary>
    /// 進行状況をカード表示に反映する。
    /// </summary>
    public void RefreshProgressDisplay()
    {
        for (int i = 0; i < cards.Length; i++)
        {
            UpdateCardData(cards[i], cardStageIndices[i]);
        }
    }

    // 指定方向のステージ配置へ4枚のカードを移動させる。
    private void PlayCardSlide(int destinationIndex, int direction)
    {
        cardSlideSequence?.Kill();

        int[] desiredIndices = direction > 0
            ? new[]
            {
                destinationIndex - 1,
                destinationIndex,
                destinationIndex + 1,
                destinationIndex + 2
            }
            : new[]
            {
                destinationIndex - 2,
                destinationIndex - 1,
                destinationIndex,
                destinationIndex + 1
            };

        bool[] usedCards = new bool[cards.Length];
        int[] assignedCards = new int[cards.Length];

        // すでに表示しているステージのカードを再利用する。
        for (int i = 0; i < desiredIndices.Length; i++)
        {
            assignedCards[i] = -1;

            for (int j = 0; j < cards.Length; j++)
            {
                if (!usedCards[j] &&
                    cardStageIndices[j] == desiredIndices[i])
                {
                    assignedCards[i] = j;
                    usedCards[j] = true;
                    break;
                }
            }
        }

        // 表示されていないステージを余っているカードに割り当てる。
        for (int i = 0; i < desiredIndices.Length; i++)
        {
            if (assignedCards[i] >= 0)
                continue;

            for (int j = 0; j < cards.Length; j++)
            {
                if (!usedCards[j])
                {
                    assignedCards[i] = j;
                    usedCards[j] = true;
                    break;
                }
            }
        }

        cardSlideSequence = DOTween.Sequence();

        RectTransform centerCardRect = null;

        for (int i = 0; i < desiredIndices.Length; i++)
        {
            int cardSlot = assignedCards[i];
            int stageIndex = desiredIndices[i];

            StageCardView card = cards[cardSlot];
            RectTransform rect = card.GetComponent<RectTransform>();

            bool isNewCard = cardStageIndices[cardSlot] != stageIndex;

            // 新しいステージを割り当てる。
            if (isNewCard)
            {
                card.Group.alpha = 0f;

                cardStageIndices[cardSlot] = stageIndex;
                UpdateCardData(card, stageIndex);

                float startX = direction > 0
                    ? (stageIndex - currentIndex) * cardSpacing
                    : (stageIndex - currentIndex - 1) * cardSpacing;

                rect.anchoredPosition = new Vector2(startX, 0f);
                rect.localScale = Vector3.one * sideCardScale;
            }

            float targetX =
                (stageIndex - destinationIndex) * cardSpacing;

            int distance = Mathf.Abs(stageIndex - destinationIndex);

            float targetScale = distance == 0
                ? cardScale
                : sideCardScale;

            float targetAlpha =
                GetCardAlpha(stageIndex, destinationIndex);

            cardSlideSequence.Join(
                rect.DOAnchorPosX(targetX, currentSlideDuration)
                    .SetEase(Ease.OutCubic));

            if (distance == 0)
            {
                float peakScale =
                    targetScale * centerPeakScaleMultiplier;

                centerCardRect = rect;

                cardSlideSequence.Join(
                    rect.DOScale(peakScale, currentSlideDuration)
                        .SetEase(Ease.OutCubic));
            }
            else
            {
                cardSlideSequence.Join(
                    rect.DOScale(targetScale, currentSlideDuration));
            }

            cardSlideSequence.Join(
                card.Group.DOFade(targetAlpha, currentSlideDuration)
                    .SetEase(Ease.OutCubic));
        }

        // 中央到着後、通常サイズに縮小する。
        if (centerCardRect != null)
        {
            cardSlideSequence.Append(
                centerCardRect.DOScale(cardScale, centerScaleDownDuration)
                    .SetEase(Ease.OutCubic));
        }

        cardSlideSequence
            .OnComplete(() => CompleteCardTransition(destinationIndex));
    }

    // カード移動の完了処理を行う。
    private void CompleteCardTransition(int destinationIndex)
    {
        currentIndex = destinationIndex;
        targetIndex = destinationIndex;

        RefreshCardRoles();
        UpdateCubemapPreview();
        UpdateArrowVisibility();

        isAnimating = false;
        activeSlideDirection = 0;
        cardSlideSequence = null;
    }

    // 選択可能なステージがある方向だけ矢印を表示する。
    private void UpdateArrowVisibility()
    {
        leftArrow.gameObject.SetActive(currentIndex > 0);

        rightArrow.gameObject.SetActive(
            currentIndex < stageDatabase.Areas.Length - 1);
    }

    // 初期化。
    private void Start()
    {
        if (stageDatabase == null ||
            stageDatabase.Areas == null ||
            stageDatabase.Areas.Length == 0)
        {
            Debug.LogError(
                "StageDatabaseが設定されていないか、ステージデータが登録されていません。",
                this);

            enabled = false;
            return;
        }

        if (previousCard == null ||
            currentCard == null ||
            nextCard == null ||
            additionalCard == null ||
            leftArrow == null ||
            rightArrow == null)
        {
            Debug.LogError(
                "PreviousCard、CurrentCard、NextCard、左右の矢印を設定してください。",
                this);

            enabled = false;
            return;
        }

        if (navigateAction == null ||
            submitAction == null ||
            cancelAction == null)
        {
            Debug.LogError(
                "Navigate、Submit、CancelのInput Actionsを設定してください。",
                this);

            enabled = false;
            return;
        }

        previousRect = previousCard.GetComponent<RectTransform>();
        currentRect = currentCard.GetComponent<RectTransform>();
        nextRect = nextCard.GetComponent<RectTransform>();

        cards = new StageCardView[]
        {
            previousCard,
            currentCard,
            nextCard,
            additionalCard
        };

        cardStageIndices = new int[cards.Length];

        for (int i = 0; i < cards.Length; i++)
        {
            if (cards[i] == null || cards[i].Group == null)
            {
                Debug.LogError(
                    "4枚すべてのカードとCanvasGroupを設定してください。",
                    this);

                enabled = false;
                return;
            }
        }

        targetIndex = currentIndex;

        if (previousRect == null ||
            currentRect == null ||
            nextRect == null)
        {
            Debug.LogError(
                "すべてのカードにRectTransformが必要です。",
                this);

            enabled = false;
            return;
        }

        currentIndex = Mathf.Clamp(
            currentIndex,
            0,
            stageDatabase.Areas.Length - 1);

        leftArrowBaseScale = leftArrow.localScale;
        rightArrowBaseScale = rightArrow.localScale;

        InitializeCards();

        // 選択中のカードにSphereの映像を設定する。
        UpdateCubemapPreview();

        StageAreaData initialArea =
            stageDatabase.Areas[currentIndex];

        stageInfoTransition.Initialize(initialArea.displayName);

        // ページインジケーターを初期化する。
        pageIndicator.Initialize(stageDatabase.Areas.Length);
        pageIndicator.SetCurrentIndex(currentIndex, false);

        if (lockMessageText != null)
        {
            lockMessageText.gameObject.SetActive(false);
        }
    }

    // 長押しによる移動回数に応じてスライド時間を計算する。
    private float GetSlideDuration()
    {
        if (!isHoldRepeating)
        {
            return slideDuration;
        }

        holdSlideCount = Mathf.Min(holdSlideCount + 1, 4);

        float progress = (holdSlideCount - 1) / 3f;

        float speedMultiplier = Mathf.Lerp(
            1f,
            holdMaxSpeedMultiplier,
            progress);

        return slideDuration / speedMultiplier;
    }
    private void Update()
    {
        // ステージ決定後は、すべての入力を受け付けない。
        if (isSelectionConfirmed || isLoadingScene)
        {
            return;
        }

        // カード移動中も左右入力は読み取る。
        ReadDirectionInput();

        // 決定・戻る入力は各処理内で移動中かどうかを判定する。
        ReadConfirmInput();
        ReadBackInput();
    }

    private void OnDestroy()
    {
        cardSlideSequence?.Kill();

        if (cards != null)
        {
            foreach (StageCardView card in cards)
            {
                if (card == null)
                    continue;

                card.transform.DOKill();

                if (card.Group != null)
                    card.Group.DOKill();
            }
        }

        if (leftArrow != null)
            leftArrow.DOKill();

        if (rightArrow != null)
            rightArrow.DOKill();

        stageInfoTransition?.KillTransition();
    }

    /// <summary>
    /// Navigateアクションから左右入力を読み取る。
    /// </summary>
    private void ReadDirectionInput()
    {
        if (navigateAction == null || navigateAction.action == null)
            return;

        // キーボードとゲームパッドの入力をVector2で取得する。
        Vector2 input = navigateAction.action.ReadValue<Vector2>();

        float horizontal = input.x;
        float absHorizontal = Mathf.Abs(horizontal);

        int direction = 0;

        // 入力状態に応じてヒステリシスを適用する。
        if (isStickEngaged)
        {
            if (absHorizontal <= resetThreshold)
            {
                isStickEngaged = false;
            }
            else
            {
                direction = horizontal < 0f ? -1 : 1;
            }
        }
        else if (absHorizontal >= stickThreshold)
        {
            isStickEngaged = true;
            direction = horizontal < 0f ? -1 : 1;
        }

        // 移動できない方向への入力は無効にする。
        if ((direction < 0 && targetIndex <= 0) ||
            (direction > 0 &&
             targetIndex >= stageDatabase.Areas.Length - 1))
        {
            heldDirection = 0;
            repeatTimer = 0f;

            isHoldRepeating = false;
            holdSlideCount = 0;

            return;
        }

        // 入力が解除されたら長押し時間をリセットする。
        if (direction == 0)
        {
            heldDirection = 0;
            repeatTimer = 0f;

            isHoldRepeating = false;
            holdSlideCount = 0;

            return;
        }

        // 入力方向が変わった瞬間に1回移動する。
        if (heldDirection != direction)
        {
            heldDirection = direction;
            repeatTimer = holdStartDelay;

            isHoldRepeating = false;
            holdSlideCount = 0;

            RequestDirection(direction);
            return;
        }

        // 同じ方向の入力が続いている場合、連続入力の時間を計測する。
        repeatTimer -= Time.deltaTime;

        if (repeatTimer <= 0f)
        {
            repeatTimer = repeatInterval;

            isHoldRepeating = true;

            RequestDirection(direction);
        }
    }

    // 指定された方向への移動を要求する。
    private void RequestDirection(int direction)
    {
        if (isSelectionConfirmed || isLoadingScene)
            return;

        int destination = targetIndex + direction;

        if (destination < 0 ||
            destination >= stageDatabase.Areas.Length)
        {
            return;
        }

        StartCardTransition(destination, direction);
    }

    // カード、エリア名、ページインジケーターの移動を開始する。
    private void StartCardTransition(int destinationIndex, int direction)
    {
        cardSlideSequence?.Kill();

        // 移動SE
        seController.PlaySelectMove();

        // カード移動中であることを記録する
        isAnimating = true;

        activeSlideDirection = direction;
        targetIndex = destinationIndex;

        currentSlideDuration = GetSlideDuration();

        if (lockMessageText != null)
            lockMessageText.gameObject.SetActive(false);

        string currentAreaName =
            stageDatabase.Areas[currentIndex].displayName;

        stageInfoTransition.ResetTo(currentAreaName);

        if (destinationIndex != currentIndex)
        {
            stageInfoTransition.PlayTransition(
                stageDatabase.Areas[destinationIndex].displayName,
                direction,
                infoStartDelay);
        }

        pageIndicator.SetCurrentIndex(
            destinationIndex,
            true,
            pageStartDelay);

        if (direction < 0)
            PlayArrowAnimation(leftArrow, leftArrowBaseScale);
        else
            PlayArrowAnimation(rightArrow, rightArrowBaseScale);

        PlayCardSlide(destinationIndex, direction);
    }

    /// <summary>
    /// Cancelアクションの入力を読み取る。
    /// </summary>
    private bool ReadBackInput()
    {
        if (cancelAction == null ||
            cancelAction.action == null ||
            isAnimating ||
            isLoadingScene)
        {
            return false;
        }

        // 押された瞬間だけ検出する。
        bool backPressed =
            cancelAction.action.WasPressedThisFrame();

        if (backPressed)
        {
            ReturnToTitle();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Submitアクションの入力を読み取る。
    /// </summary>
    private void ReadConfirmInput()
    {
        if (submitAction == null || submitAction.action == null)
            return;

        // 押された瞬間だけ決定する。
        if (submitAction.action.WasPressedThisFrame())
        {
            ConfirmSelection();
        }
    }

    /// <summary>
    /// 前のステージへカードをスライドさせる。
    /// </summary>
    public void SelectPrevious()
    {
        RequestDirection(-1);
    }

    /// <summary>
    /// 次のステージへカードをスライドさせる。
    /// </summary>
    public void SelectNext()
    {
        RequestDirection(1);
    }

    // カードの役割を入れ替えた後、RectTransformを取得し直す。
    private void RefreshRectReferences()
    {
        previousRect = previousCard.GetComponent<RectTransform>();
        currentRect = currentCard.GetComponent<RectTransform>();
        nextRect = nextCard.GetComponent<RectTransform>();
    }

    // 4枚のカードにステージ情報を割り当て、初期配置する。
    private void InitializeCards()
    {
        for (int i = 0; i < cards.Length; i++)
        {
            int stageIndex = currentIndex + i - 1;

            cardStageIndices[i] = stageIndex;

            UpdateCardData(cards[i], stageIndex);

            RectTransform rect =
                cards[i].GetComponent<RectTransform>();

            float x = (stageIndex - currentIndex) * cardSpacing;
            float alpha = GetCardAlpha(stageIndex, currentIndex);

            SetCardPosition(
                rect,
                x,
                Mathf.Abs(stageIndex - currentIndex) == 0
                    ? cardScale
                    : sideCardScale,
                alpha);
        }

        RefreshCardRoles();
        UpdateArrowVisibility();
    }

    // 指定したステージの情報をカードに設定する。
    private void UpdateCardData(StageCardView card, int stageIndex)
    {
        if (stageIndex < 0 ||
            stageIndex >= stageDatabase.Areas.Length)
        {
            card.SetData("", null, StageAreaStatus.Unplayed);
            return;
        }

        StageAreaData area = stageDatabase.Areas[stageIndex];

        StageAreaStatus status =
            StageProgressManager.GetAreaStatus(
                stageIndex,
                GetSceneNames());

        card.SetData(
            area.displayName,
            area.screenshot,
            status);
    }

    // 中央は不透明、左右は半透明、画面外の予備カードは透明にする。
    private float GetCardAlpha(int stageIndex, int centerIndex)
    {
        if (stageIndex < 0 ||
            stageIndex >= stageDatabase.Areas.Length)
        {
            return 0f;
        }

        int distance = Mathf.Abs(stageIndex - centerIndex);

        if (distance == 0)
            return 1f;

        if (distance == 1)
            return 0.5f;

        return 0f;
    }

    // 現在の選択位置に合わせてカードの役割を更新する。
    private void RefreshCardRoles()
    {
        previousCard = FindCard(currentIndex - 1);
        currentCard = FindCard(currentIndex);
        nextCard = FindCard(currentIndex + 1);

        RefreshRectReferences();

        // 選択中のカードを最前面に移動する。
        currentCard.transform.SetAsLastSibling();
    }

    // 指定ステージを表示しているカードを取得する。
    private StageCardView FindCard(int stageIndex)
    {
        for (int i = 0; i < cards.Length; i++)
        {
            if (cardStageIndices[i] == stageIndex)
                return cards[i];
        }

        return null;
    }

    // カードの位置、大きさ、透明度を設定する。
    private void SetCardPosition(
        RectTransform rect,
        float x,
        float scale,
        float alpha)
    {
        rect.DOKill();
        rect.anchoredPosition = new Vector2(x, 0f);
        rect.localScale = Vector3.one * scale;

        StageCardView card = rect.GetComponent<StageCardView>();

        if (card != null && card.Group != null)
        {
            card.Group.alpha = alpha;
        }
    }

    // 矢印を一瞬拡大して元のサイズに戻す。
    private void PlayArrowAnimation(
        Transform arrow,
        Vector3 baseScale)
    {
        arrow.DOKill();
        arrow.localScale = baseScale;

        arrow.DOScale(
                baseScale * arrowScaleMultiplier,
                arrowAnimationDuration)
            .SetLoops(2, LoopType.Yoyo)
            .SetEase(Ease.OutCubic)
            .SetUpdate(true);
    }

    /// <summary>
    /// ステージを非同期で読み込み、カメラの出発演出が整ったらシーンを切り替える。
    /// </summary>
    private IEnumerator LoadStageScene(string sceneName)
    {
        Debug.Log($"[Scene] 読み込み開始: {Time.time}");

        isLoadingScene = true;

        if (cameraTransitionController == null)
        {
            Debug.LogError(
                "StageCameraTransitionControllerが設定されていません。",
                this);

            isLoadingScene = false;
            isAnimating = false;
            yield break;
        }

        AsyncOperation operation =
            SceneManager.LoadSceneAsync(sceneName);

        if (operation == null)
        {
            Debug.LogError(
                $"シーンの読み込みを開始できませんでした: {sceneName}",
                this);

            isLoadingScene = false;
            isAnimating = false;
            yield break;
        }

        operation.allowSceneActivation = false;

        if (!cameraTransitionController.BeginDeparture())
        {
            Debug.LogError(
                "カメラの出発演出を開始できませんでした。",
                this);

            operation.allowSceneActivation = true;

            isLoadingScene = false;
            isAnimating = false;
            yield break;
        }

        // シーンの読み込みとカメラの移動を並行して進める。
        while (operation.progress < 0.9f ||
               !cameraTransitionController.IsDepartureReady)
        {
            yield return null;
        }

        operation.allowSceneActivation = true;

        yield return new WaitUntil(() => operation.isDone);
    }

    /// <summary>
    /// 中央に表示されているエリアのシーンへ遷移する。
    /// </summary>
    public void ConfirmSelection()
    {
        if (isLoadingScene || isSelectionConfirmed)
            return;

        if (stageDatabase == null ||
            stageDatabase.Areas == null ||
            stageDatabase.Areas.Length == 0 ||
            //isAnimating ||
            isLoadingScene)
        {
            return;
        }

        // 現在の移動先を決定対象にする。
        int selectedIndex = targetIndex;


        // ロック中のエリアは決定できない。
        if (!StageProgressManager.IsAreaUnlocked(
            selectedIndex,
            GetSceneNames()))
        {
            if (lockMessageText != null)
            {
                lockMessageText.text =
                    "前のエリアをクリアすると開放されます";

                lockMessageText.gameObject.SetActive(true);
            }

            return;
        }

        if (transitionManager == null)
        {
            Debug.LogError(
                "TransitionManagerが設定されていません。",
                this);

            return;
        }

        string sceneName =
            stageDatabase.Areas[selectedIndex].sceneName;

        if (string.IsNullOrWhiteSpace(sceneName))
        {
            Debug.LogError(
                "遷移先のシーン名が設定されていません。",
                this);

            return;
        }

        // 移動中の場合は、移動先までアニメーションを完了させる。
        cardSlideSequence?.Complete();

        // 移動先のカードを取得する。
        StageCardView selectedCard = FindCard(selectedIndex);

        if (selectedCard == null)
        {
            Debug.LogError(
                "決定対象のカードが見つかりません。",
                this);

            return;
        }

        if (lockMessageText != null)
        {
            lockMessageText.gameObject.SetActive(false);
        }

        // 決定SE
        seController.PlayConfirm();

        // 決定後の入力を受け付けない。
        isSelectionConfirmed = true;
        isAnimating = true;

        // エリア名の切り替えを停止し、選択先の表示に確定する。
        stageInfoTransition.ResetTo(
            stageDatabase.Areas[selectedIndex].displayName
        );

        // ページインジケーターのアニメーションを停止する。
        pageIndicator.StopAnimations();

        // 入力の連続状態をリセットする。
        heldDirection = 0;
        repeatTimer = 0f;
        isStickEngaged = false;
        isHoldRepeating = false;
        holdSlideCount = 0;

        // 移動中の場合は、移動先までアニメーションを完了させる。
        cardSlideSequence?.Complete();

        // エリア名や矢印のアニメーションを停止する。
        stageInfoTransition?.KillTransition();

        leftArrow.DOKill();
        rightArrow.DOKill();

        // ワープ演出を開始する。
        if (stageWarpController != null)
        {
            bool warpStarted = stageWarpController.PlayWarp(
                selectedCard,
                () =>
                {
                    StartCoroutine(LoadStageScene(sceneName));
                });

            if (!warpStarted)
            {
                Debug.LogError("ワープ演出を開始できませんでした。", this);

                isSelectionConfirmed = false;
                isAnimating = false;
            }
        }
        else
        {
            Debug.LogError("StageWarpControllerが設定されていません。", this);

            isSelectionConfirmed = false;
            isAnimating = false;
        }

        //// 選択中のカードを拡大する。
        //if (stageWarpController != null)
        //{
        //    stageWarpController.PlayWarp(
        //        selectedCard,
        //        () =>
        //        {
        //            StartCoroutine(LoadStageScene(sceneName));
        //        });
        //}
        //else
        //{
        //    Debug.LogError(
        //        "StageWarpControllerが設定されていません。",
        //        this);

        //    isSelectionConfirmed = false;
        //    isAnimating = false;
        //}
    }

    /// <summary>
    /// 選択中のカードだけSphereの映像を表示する。
    /// </summary>
    private void UpdateCubemapPreview()
    {
        if (cubemapPreviewController == null)
            return;

        // まず、すべてのカードを通常画像表示にする。
        foreach (StageCardView card in cards)
        {
            card.SetPreviewActive(false);
        }

        StageAreaData area = stageDatabase.Areas[currentIndex];

        StageCardView selectedCard = FindCard(currentIndex);

        if (selectedCard == null || area.cubemap == null)
            return;

        cubemapPreviewController.SetCubemap(area.cubemap);

        selectedCard.SetPreviewTexture(
            cubemapPreviewController.PreviewTexture);

        selectedCard.SetPreviewActive(true);
    }

    /// <summary>
    /// タイトル画面へFade演出で遷移する。
    /// </summary>
    private void ReturnToTitle()
    {
        if (transitionManager == null)
        {
            Debug.LogError(
                "TransitionManagerが設定されていません。",
                this);

            return; 
        }

        // 戻るSE
        seController.PlayCancel();

        isSelectionConfirmed = true;
        isAnimating = true;

        transitionManager.TransitionToScene(
            "TitleScene",
            TransitionManager.TransitionType.Fade);
    }
}
