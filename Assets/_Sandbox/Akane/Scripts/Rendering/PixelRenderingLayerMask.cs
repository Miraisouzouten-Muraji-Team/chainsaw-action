namespace Project.Rendering.Pixel
{
    /// <summary>
    /// ピクセル描画と透明描画の振り分けに使用するRendering Layer。
    /// </summary>
    public static class PixelRenderingLayerMask
    {
        public const uint NEAR = 1u << 24;
        public const uint MIDDLE = 1u << 25;
        public const uint FAR = 1u << 26;

        public const uint SPRITE_NEAR = 1u << 27;
        public const uint SPRITE_MIDDLE = 1u << 28;
        public const uint SPRITE_FAR = 1u << 29;
        public const uint TRANSPARENT_EFFECT = 1u << 30;

        // 既存のCapture Cameraが参照するマスクは変更しない。
        public const uint ALL = NEAR | MIDDLE | FAR;
        public const uint SPRITE_ALL = SPRITE_NEAR | SPRITE_MIDDLE | SPRITE_FAR;
        public const uint TRANSPARENT_ALL = SPRITE_ALL | TRANSPARENT_EFFECT;
        public const uint MANAGED = ALL | TRANSPARENT_ALL;

        public static uint GetMask(PixelRenderGroup group)
        {
            return group switch
            {
                PixelRenderGroup.Near => NEAR,
                PixelRenderGroup.Middle => MIDDLE,
                PixelRenderGroup.Far => FAR,
                _ => 0u
            };
        }

        public static uint GetSpriteMask(PixelRenderGroup group)
        {
            return group switch
            {
                PixelRenderGroup.Near => SPRITE_NEAR,
                PixelRenderGroup.Middle => SPRITE_MIDDLE,
                PixelRenderGroup.Far => SPRITE_FAR,
                _ => 0u
            };
        }
    }
}
