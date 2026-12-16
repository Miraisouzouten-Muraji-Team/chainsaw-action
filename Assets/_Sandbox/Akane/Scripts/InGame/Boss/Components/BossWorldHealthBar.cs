using UnityEngine;

namespace Project.InGame.Boss
{
    [DefaultExecutionOrder(110)] // カメラの追従後に画面上の表示位置を決める。
    [RequireComponent(typeof(EnemyHealthBar), typeof(CanvasGroup))]
    public sealed class BossWorldHealthBar : MonoBehaviour
    {
        private BossShieldController shield;
        private BossShieldMotionController shieldMotion;
        private EnemyHealth displayHealth;
        private CanvasGroup visibility;
        private RectTransform canvasRect;
        private Canvas fallbackCanvas;
        private float shieldPadding;

        internal static BossWorldHealthBar Create(
            EnemyHealthBar prefab, BossShieldController shield, EnemyHealth displayHealthPrefab,
            BossShieldMotionController shieldMotion, float shieldPadding)
        {
            var sharedCanvas = FindAnyObjectByType<EnemyHealthBarCanvas>();
            Canvas fallbackCanvas = null;
            if (sharedCanvas == null)
            {
                var canvasObject = new GameObject("Boss Health Bar Canvas", typeof(RectTransform), typeof(Canvas));
                canvasObject.layer = prefab.gameObject.layer;
                fallbackCanvas = canvasObject.GetComponent<Canvas>();
                fallbackCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            }

            var canvasRect = (RectTransform)(sharedCanvas != null ? sharedCanvas.transform : fallbackCanvas.transform);
            EnemyHealthBar view = Instantiate(prefab, canvasRect, false);
            view.gameObject.name = "Boss Shield Health Bar";

            var bar = view.gameObject.AddComponent<BossWorldHealthBar>();
            bar.shield = shield;
            bar.shieldMotion = shieldMotion;
            // 盾が再生するたびに、未消耗の表示用HPを用意する。
            bar.displayHealth = Instantiate(displayHealthPrefab, view.transform, false);
            bar.shieldPadding = shieldPadding;
            bar.canvasRect = canvasRect;
            bar.fallbackCanvas = fallbackCanvas;
            bar.visibility = bar.GetComponent<CanvasGroup>();
            bar.visibility.blocksRaycasts = false;
            bar.visibility.interactable = false;
            bar.ObserveHealth();
            view.Bind(bar.displayHealth);
            bar.UpdatePosition();
            return bar;
        }

        private void OnEnable()
        {
            if (shield != null)
                ObserveHealth();
        }

        private void OnDisable()
        {
            if (shield != null)
                shield.HealthChanged -= OnHealthChanged;
        }

        private void ObserveHealth()
        {
            OnHealthChanged(shield.CurrentHealth, shield.MaxHealth);
            shield.HealthChanged += OnHealthChanged;
        }

        private void OnHealthChanged(float currentHealth, float maxHealth)
        {
            // 非アクティブな表示専用EnemyHealthへHP割合を同期する。
            int remaining = Mathf.CeilToInt(Mathf.Clamp01(currentHealth / maxHealth) * displayHealth.MaxHealth);
            displayHealth.TakeDamage(displayHealth.CurrentHealth - remaining);
        }

        private void LateUpdate() => UpdatePosition();

        private void UpdatePosition()
        {
            Camera camera = Camera.main;
            if (camera != null && shieldMotion != null)
            {
                Vector3 anchor = shieldMotion.HealthBarAnchorPosition + Vector3.up * shieldPadding;
                Vector3 screenPosition = camera.WorldToScreenPoint(anchor);
                if (screenPosition.z >= camera.nearClipPlane && screenPosition.z <= camera.farClipPlane &&
                    camera.pixelRect.Contains(screenPosition) &&
                    RectTransformUtility.ScreenPointToWorldPointInRectangle(
                        canvasRect, screenPosition, null, out Vector3 canvasPosition))
                {
                    transform.position = canvasPosition;
                    visibility.alpha = 1f;
                    return;
                }
            }

            visibility.alpha = 0f;
        }

        internal void Remove()
        {
            gameObject.SetActive(false);
            Destroy(fallbackCanvas != null ? fallbackCanvas.gameObject : gameObject);
        }
    }
}
