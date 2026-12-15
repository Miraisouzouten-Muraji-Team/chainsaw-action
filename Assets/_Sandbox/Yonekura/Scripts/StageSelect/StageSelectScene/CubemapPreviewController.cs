using UnityEngine;

/// <summary>
/// SphereにCubemapを適用し、専用カメラで撮影する。
/// </summary>
public class CubemapPreviewController : MonoBehaviour
{
    [Header("表示設定")]
    [SerializeField] private Renderer previewSphere;
    [SerializeField] private Camera previewCamera;
    [SerializeField] private RenderTexture previewTexture;

    [Header("Shader設定")]
    [Tooltip("Shader Graphで設定したCubemapプロパティのReference名。")]
    [SerializeField] private string cubemapProperty = "_Cube";

    private MaterialPropertyBlock propertyBlock;
    private int cubemapPropertyId;

    private void Awake()
    {
        if (previewSphere == null ||
            previewCamera == null ||
            previewTexture == null)
        {
            Debug.LogError(
                "Sphere、Camera、RenderTextureを設定してください。",
                this);

            enabled = false;
            return;
        }

        propertyBlock = new MaterialPropertyBlock();
        cubemapPropertyId = Shader.PropertyToID(cubemapProperty);

        previewCamera.targetTexture = previewTexture;
    }

    /// <summary>
    /// Sphereに適用するCubemapを切り替える。
    /// </summary>
    public void SetCubemap(Cubemap cubemap)
    {
        if (cubemap == null)
        {
            Debug.LogWarning("Cubemapが設定されていません。", this);
            return;
        }

        previewSphere.GetPropertyBlock(propertyBlock);
        propertyBlock.SetTexture(cubemapPropertyId, cubemap);
        previewSphere.SetPropertyBlock(propertyBlock);
    }

    /// <summary>
    /// カードに表示するRenderTextureを取得する。
    /// </summary>
    public RenderTexture PreviewTexture => previewTexture;
}
