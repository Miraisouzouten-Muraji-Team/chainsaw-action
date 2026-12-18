
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Capture Cameraが描画するRendering Layerを指定する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PixelCaptureRenderingLayerFilter : MonoBehaviour
    {
        [SerializeField] private uint _renderingLayerMask = uint.MaxValue;

        public uint RenderingLayerMask
        {
            get => _renderingLayerMask;
            set => _renderingLayerMask = value;
        }
    }

    /// <summary>
    /// Capture CameraにだけRendering Layerの描画制限を適用する。
    /// 通常CameraはURP標準の描画対象設定を維持する。
    /// </summary>
    internal static class PixelCaptureFiltering
    {
        public static FilteringSettings ForCamera(FilteringSettings settings, Camera camera)
        {
            if (camera != null &&
                camera.TryGetComponent(out PixelCaptureRenderingLayerFilter filter) &&
                filter.isActiveAndEnabled)
            {
                settings.renderingLayerMask = filter.RenderingLayerMask;
            }

            return settings;
        }
    }

    /// <summary>
    /// Registers identical, explicitly grouped game cameras for same-context main-light shadow reuse.
    /// Other cameras and independent render requests retain the normal URP shadow path.
    /// </summary>
    public static class PixelMainLightShadowSharing
    {
        private static bool s_ContextActive;
        private static bool s_AmbiguousGroup;
        private static Camera s_Main;
        private static Camera s_Near;
        private static Camera s_Middle;
        private static Camera s_Far;

        internal static void BeginContext()
        {
            EndContext();
            s_ContextActive = true;
        }

        internal static void EndContext()
        {
            s_ContextActive = false;
            s_AmbiguousGroup = false;
            s_Main = s_Near = s_Middle = s_Far = null;
            Internal.MainLightShadowCasterPass.ResetPixelShadowCache();
        }

        /// <summary>
        /// Register only cameras rendering the same game view, during beginContextRendering.
        /// </summary>
        public static void RegisterGroup(Camera main, Camera near, Camera middle, Camera far)
        {
            if (!s_ContextActive || s_AmbiguousGroup || main == null || near == null || middle == null || far == null)
                return;

            if (main == near || main == middle || main == far || near == middle || near == far || middle == far)
                return;

            // A second group in the same context is deliberately not shared.
            if (s_Main != null && (s_Main != main || s_Near != near || s_Middle != middle || s_Far != far))
            {
                s_AmbiguousGroup = true;
                return;
            }

            s_Main = main;
            s_Near = near;
            s_Middle = middle;
            s_Far = far;
        }

        internal static bool CanShare(Camera camera)
        {
            return s_ContextActive && !s_AmbiguousGroup && s_Main != null && camera != null &&
                (camera == s_Main || camera == s_Near || camera == s_Middle || camera == s_Far);
        }
    }

}
