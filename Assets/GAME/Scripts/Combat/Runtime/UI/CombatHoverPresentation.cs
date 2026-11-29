using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Game.Combat.UI
{
    /// <summary>Animates visuals without moving the button's input rectangle.</summary>
    public sealed class CombatHoverPresentation : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private RectTransform _visual;
        private CanvasGroup _group;
        private float _scale = 1f;
        private float _lift;
        private float _amount;
        private bool _hovered;

        public void Configure(RectTransform visual, float scale, float lift)
        {
            _visual = visual;
            _scale = scale;
            _lift = lift;
            _group = visual.GetComponent<CanvasGroup>();
            if (_group == null) _group = visual.gameObject.AddComponent<CanvasGroup>();
            _group.blocksRaycasts = false;
        }

        public void OnPointerEnter(PointerEventData eventData) => _hovered = true;
        public void OnPointerExit(PointerEventData eventData) => _hovered = false;

        private void Update()
        {
            if (_visual == null) return;
            _amount = Mathf.MoveTowards(_amount, _hovered ? 1f : 0f, Time.unscaledDeltaTime / 0.12f);
            _visual.localScale = Vector3.one * Mathf.Lerp(1f, _scale, _amount);
            _visual.anchoredPosition = Vector2.up * (_lift * _amount);
            _group.alpha = Mathf.Lerp(0.86f, 1f, _amount);
        }

        private void OnDisable()
        {
            _hovered = false;
            _amount = 0f;
            if (_visual != null)
            {
                _visual.localScale = Vector3.one;
                _visual.anchoredPosition = Vector2.zero;
            }
            if (_group != null) _group.alpha = 0.86f;
        }
    }
}
