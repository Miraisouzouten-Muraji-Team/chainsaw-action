using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

public sealed class EnemyDiggingPieceMeshBaker : EditorWindow
{
    private const string MeshArrayField = "bakedPieceMeshes";
    private const string BoundaryTextureField = "bakedCutBoundaryTexture";
    private const string BakeScaleField = "bakedSkinnedSourceScale";
    private const string SOURCE_COUNT_FIELD = "bakedSourceCount";
    private const string PRIMARY_SOURCE_MESH_FIELD = "bakedPrimarySourceMesh";
    private const string SECONDARY_SOURCE_MESH_FIELD = "bakedSecondarySourceMesh";
    private static readonly string[] PreviewModes = { "Original", "Assembled", "Exploded", "Single Piece" };
    private const string BAKED_PRIMARY_COUNT_FIELD = "bakedPrimaryPieceCount";
    private const string BAKED_SECONDARY_COUNT_FIELD = "bakedSecondaryPieceCount";

    [SerializeField] private GameObject prefab;
    private PreviewRenderUtility preview;
    private Mesh[] sourceMeshes;
    private Mesh[] pieces;
    private string[] pieceLabels;
    private int primaryPreviewPieceCount;
    private int secondaryPreviewPieceCount;
    private bool[] ownsSourceMeshes;
    private Material[][] sourceMaterials;
    private Material cutMaterial;
    private MaterialPropertyBlock cutProperties;
    private Matrix4x4[] sourceMatrices;
    private Matrix4x4[] pieceMatrices;
    private Bounds sourceBounds;
    private string sourceName;
    private string status;
    private MessageType statusType;
    private int previewMode = 1;
    private int pieceIndex;
    private Vector2 orbit = new Vector2(20f, 25f);
    private float zoom = 1f;

    [MenuItem("Tools/Enemy/Digging Piece Mesh Baker")]
    private static void Open()
    {
        var window = GetWindow<EnemyDiggingPieceMeshBaker>("Digging Piece Mesh Baker");
        window.minSize = new Vector2(420f, 320f);
        if (GetComponentFromPrefab(Selection.activeGameObject) != null)
        {
            window.prefab = Selection.activeGameObject;
        }

        window.ReloadPreview();
    }

    private void OnEnable() => ReloadPreview();

    private void OnDisable()
    {
        ClearSource();
        preview?.Cleanup();
        preview = null;
    }

    private void OnGUI()
    {
        EditorGUI.BeginChangeCheck();
        var selectedPrefab = (GameObject)EditorGUILayout.ObjectField("Enemy Prefab", prefab, typeof(GameObject), false);
        if (EditorGUI.EndChangeCheck())
        {
            prefab = selectedPrefab;
            ReloadPreview();
        }

        using (new EditorGUI.DisabledScope(prefab == null))
        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUI.DisabledScope(sourceMeshes == null || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button(sourceMeshes?.Length == 2
                    ? $"Bake {primaryPreviewPieceCount} + {secondaryPreviewPieceCount} Meshes and Save to Prefab"
                    : $"Bake {primaryPreviewPieceCount} Meshes and Save to Prefab"))
                {
                    BakeSelectedPrefab();
                }
            }

            if (GUILayout.Button("Reload", GUILayout.Width(80f)))
            {
                ReloadPreview();
            }
        }

        if (!string.IsNullOrEmpty(status))
        {
            EditorGUILayout.HelpBox(status, statusType);
        }

        if (sourceMeshes == null)
        {
            return;
        }

        EditorGUILayout.LabelField("Split Source", sourceName);
        using (new EditorGUI.DisabledScope(true))
        {
            EditorGUILayout.ObjectField("Cut Surface Material", cutMaterial, typeof(Material), false);
        }

        if (pieces != null)
        {
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Rebuild Emission from Saved Meshes"))
                    BakeSelectedPrefab(rebuildSavedEmission: true);
            }
        }

        if (pieces != null)
        {
            previewMode = GUILayout.Toolbar(previewMode, PreviewModes);
            if (previewMode == 3)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    pieceIndex = EditorGUILayout.Popup("Piece", pieceIndex, pieceLabels);
                    if (GUILayout.Button("Ping Mesh", GUILayout.Width(100f)))
                    {
                        EditorGUIUtility.PingObject(pieces[pieceIndex]);
                    }
                }
            }
        }

        EditorGUILayout.LabelField("Drag to rotate · Scroll to zoom", EditorStyles.miniLabel);
        DrawPreview(GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)));
    }

    private void BakeSelectedPrefab(bool rebuildSavedEmission = false)
    {
        try
        {
            string outputFolder = Bake(prefab, out int savedPieceCount, rebuildSavedEmission);
            ReloadPreview();
            SetStatus($"Saved {savedPieceCount} meshes and verified the prefab references.\n{outputFolder}", MessageType.Info);
            Debug.Log(status, prefab);
        }
        catch (Exception exception)
        {
            SetStatus(exception.Message, MessageType.Error);
            Debug.LogException(exception, prefab);
        }
    }

    private static string Bake(GameObject prefabAsset, out int savedPieceCount, bool rebuildSavedEmission)
    {
        string prefabPath = AssetDatabase.GetAssetPath(prefabAsset);
        if (GetComponentFromPrefab(prefabAsset) == null)
        {
            throw new InvalidOperationException("Select a prefab asset with EnemyDiggingMeshDeathEffect on its root.");
        }

        PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
        if ((stage != null && stage.assetPath == prefabPath && stage.scene.isDirty) ||
            EditorUtility.IsDirty(prefabAsset) || !AssetDatabase.IsOpenForEdit(prefabPath))
        {
            throw new InvalidOperationException("Save the target prefab's pending edits and make it writable before baking.");
        }

        string name = Path.GetFileNameWithoutExtension(prefabPath);
        string parentFolder = Path.GetDirectoryName(prefabPath).Replace('\\', '/');
        string outputFolder = $"{parentFolder}/{name}/DiggingPieces";
        GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
        var generated = new List<Mesh>();
        Mesh[] inputs = null;
        bool[] ownsInputs = null;
        Texture2D boundaryTexture = null;
        try
        {
            var effect = root.GetComponent<EnemyDiggingMeshDeathEffect>();
            if (!effect.TryValidateEditorPieceCounts(out string countIssue))
            {
                throw new InvalidOperationException(countIssue);
            }
            generated.Capacity = effect.EditorTotalPieceCount;
            inputs = new Mesh[effect.EditorSourceCount];
            ownsInputs = new bool[inputs.Length];
            int[] targetCounts = new int[inputs.Length];
            Vector3 bakeScale = Vector3.zero;
            for (int sourceIndex = 0; sourceIndex < inputs.Length; sourceIndex++)
            {
                if (!effect.TryGetEditorBakeSource(sourceIndex, out inputs[sourceIndex], out Renderer renderer, out _,
                        out ownsInputs[sourceIndex], out string reason))
                {
                    throw new InvalidOperationException(reason);
                }
                targetCounts[sourceIndex] = sourceIndex == 0 ? effect.EditorPrimaryPieceCount : effect.EditorSecondaryPieceCount;
                if (ownsInputs[sourceIndex])
                {
                    bakeScale = renderer.transform.lossyScale;
                }
            }

            if (rebuildSavedEmission)
            {
                if (!effect.TryValidateEditorBakedPieces(out string reason))
                    throw new InvalidOperationException(reason);

                using var serialized = new SerializedObject(effect);
                SerializedProperty references = serialized.FindProperty(MeshArrayField);
                bakeScale = serialized.FindProperty(BakeScaleField).vector3Value;
                var originalSubMeshCounts = new int[references.arraySize];
                for (int i = 0; i < references.arraySize; i++)
                {
                    var mesh = (Mesh)references.GetArrayElementAtIndex(i).objectReferenceValue;
                    var source = inputs[i < targetCounts[0] ? 0 : 1];
                    originalSubMeshCounts[i] = source.subMeshCount;
                    generated.Add(Instantiate(mesh));
                }
                boundaryTexture = MeshTargetCountSplitter.RebuildBakedCutEmission(generated, originalSubMeshCounts);
            }
            else if (!new MeshTargetCountSplitter().TrySplitForBake(inputs, targetCounts,
                         effect.EditorCutSurfaceUvScale, generated, out boundaryTexture, out string splitIssue))
            {
                throw new InvalidOperationException(splitIssue);
            }

            // 全分割元が成功してから、Mesh・境界テクスチャ・Prefabをまとめて保存する。
            SavePieces(root, effect, prefabPath, outputFolder, name, generated, bakeScale, boundaryTexture);
            savedPieceCount = generated.Count;
            return outputFolder;
        }
        finally
        {
            if (inputs != null && ownsInputs != null)
            {
                for (int sourceIndex = 0; sourceIndex < inputs.Length; sourceIndex++)
                    if (ownsInputs[sourceIndex] && inputs[sourceIndex] != null)
                        DestroyImmediate(inputs[sourceIndex]);
            }
            if (boundaryTexture != null && !EditorUtility.IsPersistent(boundaryTexture))
                DestroyImmediate(boundaryTexture);
            foreach (Mesh mesh in generated)
            {
                if (mesh != null && !EditorUtility.IsPersistent(mesh))
                {
                    DestroyImmediate(mesh);
                }
            }

            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void SavePieces(GameObject root, EnemyDiggingMeshDeathEffect effect, string prefabPath,
        string outputFolder, string prefabName, IReadOnlyList<Mesh> generated, Vector3 bakeScale,
        Texture2D boundaryTexture)
    {
        using var serialized = new SerializedObject(effect);
        SerializedProperty references = serialized.FindProperty(MeshArrayField);
        SerializedProperty boundaryReference = serialized.FindProperty(BoundaryTextureField);
        SerializedProperty scale = serialized.FindProperty(BakeScaleField);
        SerializedProperty sourceCount = serialized.FindProperty(SOURCE_COUNT_FIELD);
        SerializedProperty primarySourceMesh = serialized.FindProperty(PRIMARY_SOURCE_MESH_FIELD);
        SerializedProperty secondarySourceMesh = serialized.FindProperty(SECONDARY_SOURCE_MESH_FIELD);
        SerializedProperty bakedPrimaryCount = serialized.FindProperty(BAKED_PRIMARY_COUNT_FIELD);
        SerializedProperty bakedSecondaryCount = serialized.FindProperty(BAKED_SECONDARY_COUNT_FIELD);
        int expectedPrimaryCount = effect.EditorPrimaryPieceCount;
        int expectedSecondaryCount = effect.EditorSecondaryPieceCount;
        int pieceCount = effect.EditorTotalPieceCount;
        if (generated.Count != pieceCount)
        {
            throw new InvalidOperationException($"Expected {pieceCount} generated meshes, got {generated.Count}.");
        }
        int expectedSourceCount = effect.EditorSourceCount;
        Mesh expectedPrimaryMesh = expectedSourceCount == 2 ? effect.EditorPrimarySourceMesh : null;
        Mesh expectedSecondaryMesh = expectedSourceCount == 2 ? effect.EditorSecondarySourceMesh : null;
        var paths = new string[pieceCount];
        var saved = new Mesh[pieceCount];
        var identities = new (string Guid, long FileId)[pieceCount];
        for (int index = 0; index < pieceCount; index++)
        {
            generated[index].name = $"{prefabName}_DiggingPiece_{index + 1:D2}";
            paths[index] = $"{outputFolder}/{generated[index].name}.asset";
            Object referenced = index < references.arraySize
                ? references.GetArrayElementAtIndex(index).objectReferenceValue
                : null;
            string referencedPath = referenced != null ? AssetDatabase.GetAssetPath(referenced) : string.Empty;
            // 分割数を減らした後も旧Meshを自動削除しない。増やす際に残存アセットと衝突したら新規パスを使う。
            // 以前の再ベイクで採番されたMeshは、同じPrefabの同じスロットから参照されている場合のみ再利用する。
            string referencedStem = Path.GetFileNameWithoutExtension(referencedPath);
            string expectedStem = generated[index].name;
            if (referenced is Mesh && Path.GetDirectoryName(referencedPath)?.Replace('\\', '/') == outputFolder &&
                (referencedStem == expectedStem ||
                 (referencedStem.StartsWith(expectedStem, StringComparison.Ordinal) &&
                  int.TryParse(referencedStem.Substring(expectedStem.Length).Trim(), out _))) &&
                AssetDatabase.LoadMainAssetAtPath(referencedPath) == referenced)
            {
                paths[index] = referencedPath;
            }
            else if (AssetDatabase.LoadMainAssetAtPath(paths[index]) != null)
            {
                paths[index] = AssetDatabase.GenerateUniqueAssetPath(paths[index]);
            }

            Object existing = AssetDatabase.LoadMainAssetAtPath(paths[index]);
            // Never overwrite an asset that is not referenced in the matching slot.
            if ((existing != null && existing != referenced) ||
                (existing != null && (existing is not Mesh || EditorUtility.IsDirty(existing))) ||
                (existing == null && (File.Exists(paths[index]) || File.Exists(paths[index] + ".meta"))) ||
                !AssetDatabase.IsOpenForEdit(paths[index]))
            {
                throw new InvalidOperationException($"Resolve the existing asset or prefab reference before baking.\n{paths[index]}");
            }

            saved[index] = existing as Mesh;
            if (existing != null && !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(existing,
                    out identities[index].Guid, out identities[index].FileId))
                throw new IOException($"Could not read the current mesh identity at {paths[index]}.");
        }

        EnsureFolder(Path.GetDirectoryName(outputFolder).Replace('\\', '/'));
        EnsureFolder(outputFolder);

        Texture2D existingBoundary = null;
        if (boundaryTexture != null && saved[0] != null)
        {
            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(paths[0]))
            {
                if (asset is Texture2D texture && texture.name == boundaryTexture.name)
                {
                    if (EditorUtility.IsDirty(texture))
                        throw new IOException($"The boundary texture at {paths[0]} has unsaved edits.");
                    existingBoundary = texture;
                    break;
                }
            }
        }

        var previousFiles = new Dictionary<string, byte[]>();
        try
        {
            for (int index = 0; index < pieceCount; index++)
            {
                string path = paths[index];
                Mesh mesh = saved[index];
                if (mesh == null)
                {
                    previousFiles.Add(path, null);
                    AssetDatabase.CreateAsset(generated[index], path);
                }
                else
                {
                    // Preserve the existing GUID and local file ID.
                    previousFiles.Add(path, File.ReadAllBytes(path));
                    EditorUtility.CopySerialized(generated[index], mesh);
                    EditorUtility.SetDirty(mesh);
                    AssetDatabase.SaveAssetIfDirty(mesh);
                }

                saved[index] = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (saved[index] == null || !File.Exists(path) || EditorUtility.IsDirty(saved[index]))
                {
                    throw new IOException($"Could not save the mesh at {path}.");
                }
                if (identities[index].Guid != null &&
                    (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(saved[index], out string guid, out long fileId) ||
                     (guid, fileId) != identities[index]))
                    throw new IOException($"The existing mesh identity changed at {path}.");
            }

            Texture2D savedBoundary = SaveBoundaryTexture(boundaryTexture, existingBoundary, saved[0], paths[0]);
            if (!ReferencesMatch(references, saved) || boundaryReference.objectReferenceValue != savedBoundary ||
                !scale.vector3Value.Equals(bakeScale) ||
                sourceCount.intValue != expectedSourceCount || primarySourceMesh.objectReferenceValue != expectedPrimaryMesh ||
                secondarySourceMesh.objectReferenceValue != expectedSecondaryMesh ||
                bakedPrimaryCount.intValue != expectedPrimaryCount || bakedSecondaryCount.intValue != expectedSecondaryCount)
            {
                previousFiles.Add(prefabPath, File.ReadAllBytes(prefabPath));
                references.arraySize = pieceCount;
                for (int index = 0; index < pieceCount; index++)
                {
                    references.GetArrayElementAtIndex(index).objectReferenceValue = saved[index];
                }
                boundaryReference.objectReferenceValue = savedBoundary;
                scale.vector3Value = bakeScale;
                sourceCount.intValue = expectedSourceCount;
                primarySourceMesh.objectReferenceValue = expectedPrimaryMesh;
                secondarySourceMesh.objectReferenceValue = expectedSecondaryMesh;
                bakedPrimaryCount.intValue = expectedPrimaryCount;
                bakedSecondaryCount.intValue = expectedSecondaryCount;

                serialized.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.SaveAsPrefabAsset(root, prefabPath, out bool savedPrefab);
                if (!savedPrefab)
                {
                    throw new IOException($"Could not save the prefab at {prefabPath}.");
                }
            }

            GameObject reopened = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                var reloadedEffect = reopened.GetComponent<EnemyDiggingMeshDeathEffect>();
                using var reloaded = new SerializedObject(reloadedEffect);
                if (!ReferencesMatch(reloaded.FindProperty(MeshArrayField), saved) ||
                    reloaded.FindProperty(BoundaryTextureField).objectReferenceValue != savedBoundary ||
                    !reloaded.FindProperty(BakeScaleField).vector3Value.Equals(bakeScale) ||
                    reloaded.FindProperty(SOURCE_COUNT_FIELD).intValue != expectedSourceCount ||
                    reloaded.FindProperty(PRIMARY_SOURCE_MESH_FIELD).objectReferenceValue != expectedPrimaryMesh ||
                    reloaded.FindProperty(SECONDARY_SOURCE_MESH_FIELD).objectReferenceValue != expectedSecondaryMesh ||
                    reloaded.FindProperty(BAKED_PRIMARY_COUNT_FIELD).intValue != expectedPrimaryCount ||
                    reloaded.FindProperty(BAKED_SECONDARY_COUNT_FIELD).intValue != expectedSecondaryCount)
                {
                    throw new IOException("The saved prefab did not retain the meshes or bake scale.");
                }
                if (!reloadedEffect.TryValidateEditorBakedPieces(out string reason))
                {
                    throw new IOException(reason);
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(reopened);
            }
        }
        catch
        {
            RestoreFiles(previousFiles, prefabPath);
            throw;
        }
    }

    private static Texture2D SaveBoundaryTexture(Texture2D generated, Texture2D saved, Mesh owner, string path)
    {
        if (generated == null)
            return null;

        if (saved == null)
        {
            saved = generated;
            AssetDatabase.AddObjectToAsset(saved, owner);
        }
        else
        {
            EditorUtility.CopySerialized(generated, saved);
        }

        EditorUtility.SetDirty(saved);
        AssetDatabase.SaveAssetIfDirty(saved);
        if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(saved, out string _, out long localId) ||
            EditorUtility.IsDirty(saved))
            throw new IOException($"Could not save the boundary texture at {path}.");

        // Prefabを開き直すだけでは、AssetDatabaseが保存前のTextureインスタンスを返す。
        // 実際に保存された浮動小数点データを再インポートしてから参照を確定する。
        int width = generated.width;
        int height = generated.height;
        var expected = generated.GetRawTextureData<Vector4>().ToArray();
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
        {
            if (asset is not Texture2D texture ||
                !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out string _, out long candidateId) ||
                candidateId != localId)
                continue;

            if (!texture.isReadable || texture.format != TextureFormat.RGBAFloat ||
                texture.width != width || texture.height != height)
                throw new IOException($"The saved boundary texture data changed at {path}.");
            var actual = texture.GetRawTextureData<Vector4>();
            if (actual.Length != expected.Length)
                throw new IOException($"The saved boundary texture size changed at {path}.");
            for (int i = 0; i < actual.Length; i++)
                if (!actual[i].Equals(expected[i]))
                    throw new IOException($"The saved boundary texture data changed at {path}.");
            return texture;
        }
        throw new IOException($"Could not reload the saved boundary texture at {path}.");
    }

    private static void RestoreFiles(Dictionary<string, byte[]> previousFiles, string prefabPath)
    {
        // Restore the prefab first so it does not temporarily reference meshes being removed.
        if (previousFiles.Remove(prefabPath, out byte[] previousPrefab))
        {
            RestoreFile(prefabPath, previousPrefab);
        }

        foreach (var entry in previousFiles)
        {
            RestoreFile(entry.Key, entry.Value);
        }
    }

    private static void RestoreFile(string path, byte[] previousBytes)
    {
        try
        {
            if (previousBytes != null)
            {
                File.WriteAllBytes(path, previousBytes);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            }
            else if (File.Exists(path) && !AssetDatabase.DeleteAsset(path))
            {
                throw new IOException($"Could not remove the incomplete asset at {path}.");
            }
        }
        catch (Exception exception)
        {
            Debug.LogError($"Rollback failed for {path}. {exception}");
        }
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path))
        {
            return;
        }

        if (Directory.Exists(path) || File.Exists(path) || File.Exists(path + ".meta"))
        {
            throw new IOException($"The output folder is not available to AssetDatabase.\n{path}");
        }

        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        string guid = AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        if (AssetDatabase.GUIDToAssetPath(guid) != path)
        {
            throw new IOException($"Could not create the output folder at {path}.");
        }
    }

    private static bool ReferencesMatch(SerializedProperty references, IReadOnlyList<Mesh> meshes)
    {
        if (references.arraySize != meshes.Count)
        {
            return false;
        }

        for (int index = 0; index < meshes.Count; index++)
        {
            if (references.GetArrayElementAtIndex(index).objectReferenceValue != meshes[index])
            {
                return false;
            }
        }

        return true;
    }

    private void ReloadPreview()
    {
        ClearSource();
        SetStatus("Select an enemy prefab from the Project window.", MessageType.Info);
        if (prefab == null)
        {
            return;
        }

        if (GetComponentFromPrefab(prefab) == null)
        {
            SetStatus("Select a prefab asset with EnemyDiggingMeshDeathEffect on its root.", MessageType.Error);
            return;
        }

        GameObject root = null;
        try
        {
            root = PrefabUtility.LoadPrefabContents(AssetDatabase.GetAssetPath(prefab));
            var effect = root.GetComponent<EnemyDiggingMeshDeathEffect>();
            if (!effect.TryValidateEditorPieceCounts(out string countIssue))
            {
                SetStatus(countIssue, MessageType.Error);
                return;
            }
            primaryPreviewPieceCount = effect.EditorPrimaryPieceCount;
            secondaryPreviewPieceCount = effect.EditorSecondaryPieceCount;
            int sourceCount = effect.EditorSourceCount;
            sourceMeshes = new Mesh[sourceCount];
            ownsSourceMeshes = new bool[sourceCount];
            sourceMaterials = new Material[sourceCount][];
            sourceMatrices = new Matrix4x4[sourceCount];
            pieceMatrices = new Matrix4x4[sourceCount];
            sourceName = string.Empty;
            Vector3 skinnedLiveScale = Vector3.one;
            for (int sourceIndex = 0; sourceIndex < sourceCount; sourceIndex++)
            {
                if (!effect.TryGetEditorBakeSource(sourceIndex, out sourceMeshes[sourceIndex], out Renderer renderer,
                        out sourceMaterials[sourceIndex], out ownsSourceMeshes[sourceIndex], out string reason))
                {
                    throw new InvalidOperationException(reason);
                }

                Transform source = renderer.transform;
                bool skinned = renderer is SkinnedMeshRenderer;
                if (sourceIndex > 0)
                {
                    sourceName += " + ";
                }
                sourceName += skinned ? $"{renderer.name} (saved prefab pose)" : renderer.name;
                sourceMatrices[sourceIndex] = skinned
                    ? Matrix4x4.TRS(source.position, source.rotation, Vector3.one)
                    : source.localToWorldMatrix;
                pieceMatrices[sourceIndex] = sourceMatrices[sourceIndex];
                if (skinned)
                {
                    skinnedLiveScale = source.lossyScale;
                }
                Bounds bounds = TransformBounds(sourceMeshes[sourceIndex].bounds, sourceMatrices[sourceIndex]);
                if (sourceIndex == 0)
                {
                    sourceBounds = bounds;
                }
                else
                {
                    sourceBounds.Encapsulate(bounds);
                }
            }
            cutMaterial = effect.EditorCutSurfaceMaterial;
            cutProperties = effect.EditorGetCutSurfaceProperties();

            using var serialized = new SerializedObject(effect);
            SerializedProperty references = serialized.FindProperty(MeshArrayField);
            if (!effect.TryValidateEditorBakedPieces(out string configurationIssue))
            {
                SetStatus(configurationIssue, MessageType.Warning);
                return;
            }

            var reloaded = new Mesh[effect.EditorTotalPieceCount];
            for (int index = 0; index < reloaded.Length; index++)
            {
                reloaded[index] = references.GetArrayElementAtIndex(index).objectReferenceValue as Mesh;
            }
            if (!Array.TrueForAll(reloaded, mesh => EditorUtility.IsPersistent(mesh)))
            {
                SetStatus("Save all mesh references as project assets.", MessageType.Warning);
                return;
            }

            pieces = reloaded;
            pieceLabels = new string[pieces.Length];
            for (int index = 0; index < pieces.Length; index++)
            {
                pieceLabels[index] = (index + 1).ToString("D2");
            }
            pieceIndex = Mathf.Clamp(pieceIndex, 0, pieces.Length - 1);
            if (ownsSourceMeshes[0])
            {
                // Skinned Meshは従来どおりベイク時のスケールとの差分を適用する。
                pieceMatrices[0] = sourceMatrices[0] * Matrix4x4.Scale(
                    effect.EditorGetBakedSkinnedPieceScale(skinnedLiveScale));
            }
            SetStatus($"Loaded {pieces.Length} meshes from the prefab.", MessageType.Info);
        }
        catch (Exception exception)
        {
            ClearSource();
            SetStatus(exception.Message, MessageType.Error);
        }
        finally
        {
            if (root != null)
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }

    private static EnemyDiggingMeshDeathEffect GetComponentFromPrefab(GameObject asset)
    {
        return asset != null && AssetDatabase.IsMainAsset(asset) &&
            AssetDatabase.GetAssetPath(asset).EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
            ? asset.GetComponent<EnemyDiggingMeshDeathEffect>()
            : null;
    }

    private void DrawPreview(Rect rect)
    {
        Event input = Event.current;
        if (rect.Contains(input.mousePosition))
        {
            if (input.type == EventType.MouseDrag && input.button == 0)
            {
                orbit.x = Mathf.Clamp(orbit.x + input.delta.y, -89f, 89f);
                orbit.y += input.delta.x;
                input.Use();
                Repaint();
            }
            else if (input.type == EventType.ScrollWheel)
            {
                zoom = Mathf.Clamp(zoom * Mathf.Pow(1.08f, input.delta.y), 0.3f, 3f);
                input.Use();
                Repaint();
            }
        }

        if (input.type != EventType.Repaint || rect.width < 2f || rect.height < 2f)
        {
            return;
        }

        preview ??= new PreviewRenderUtility();
        bool single = pieces != null && previewMode == 3;
        bool exploded = pieces != null && previewMode == 2;
        Bounds bounds = single ? TransformBounds(pieces[pieceIndex].bounds, pieceMatrices[GetPieceSourceIndex(pieceIndex)]) : sourceBounds;
        float radius = Mathf.Max(0.001f, bounds.extents.magnitude);
        float distance = radius * 5f;
        Quaternion rotation = Quaternion.Euler(orbit.x, orbit.y, 0f);
        Camera camera = preview.camera;
        camera.transform.SetPositionAndRotation(bounds.center - rotation * Vector3.forward * distance, rotation);
        camera.orthographic = true;
        camera.orthographicSize = radius * (exploded ? 1.45f : 1.08f) * zoom * Mathf.Max(1f, rect.height / rect.width);
        camera.nearClipPlane = distance * 0.1f;
        camera.farClipPlane = distance * 2f;
        camera.clearFlags = CameraClearFlags.Color;
        camera.backgroundColor = new Color(0.19f, 0.19f, 0.19f);
        preview.lights[0].transform.rotation = rotation * Quaternion.Euler(35f, -40f, 0f);
        preview.lights[1].transform.rotation = rotation * Quaternion.Euler(340f, 140f, 0f);
        preview.ambientColor = new Color(0.55f, 0.55f, 0.55f);

        preview.BeginPreview(rect, GUIStyle.none);
        Texture rendered;
        try
        {
            if (pieces == null || previewMode == 0)
            {
                for (int sourceIndex = 0; sourceIndex < sourceMeshes.Length; sourceIndex++)
                {
                    DrawMesh(sourceMeshes[sourceIndex], sourceMatrices[sourceIndex], sourceMaterials[sourceIndex]);
                }
            }
            else if (single)
            {
                int sourceIndex = GetPieceSourceIndex(pieceIndex);
                DrawMesh(pieces[pieceIndex], pieceMatrices[sourceIndex], sourceMaterials[sourceIndex]);
            }
            else
            {
                for (int index = 0; index < pieces.Length; index++)
                {
                    Mesh mesh = pieces[index];
                    int sourceIndex = GetPieceSourceIndex(index);
                    Matrix4x4 pieceMatrix = pieceMatrices[sourceIndex];
                    Vector3 displacement = exploded
                        ? (pieceMatrix.MultiplyPoint3x4(mesh.bounds.center) - sourceBounds.center).normalized * radius * 0.36f
                        : Vector3.zero;
                    DrawMesh(mesh, Matrix4x4.Translate(displacement) * pieceMatrix, sourceMaterials[sourceIndex]);
                }
            }

            preview.Render(allowScriptableRenderPipeline: true, updatefov: false);
        }
        finally
        {
            rendered = preview.EndPreview();
        }

        GUI.DrawTexture(rect, rendered, ScaleMode.StretchToFill, false);
    }

    private int GetPieceSourceIndex(int index) => index < primaryPreviewPieceCount ? 0 : 1;

    private void DrawMesh(Mesh mesh, Matrix4x4 matrix, Material[] materials)
    {
        for (int index = 0; index < mesh.subMeshCount; index++)
        {
            Material material = index < materials.Length ? materials[index] : cutMaterial;
            if (material != null && mesh.GetIndexCount(index) > 0)
            {
                preview.DrawMesh(mesh, matrix, material, index,
                    index < materials.Length ? null : cutProperties, null, false);
            }
        }
    }

    private static Bounds TransformBounds(Bounds bounds, Matrix4x4 matrix)
    {
        Vector3 x = matrix.MultiplyVector(Vector3.right * bounds.extents.x);
        Vector3 y = matrix.MultiplyVector(Vector3.up * bounds.extents.y);
        Vector3 z = matrix.MultiplyVector(Vector3.forward * bounds.extents.z);
        var size = new Vector3(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
            Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
            Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)) * 2f;
        return new Bounds(matrix.MultiplyPoint3x4(bounds.center), size);
    }

    private void ClearSource()
    {
        if (sourceMeshes != null && ownsSourceMeshes != null)
        {
            for (int index = 0; index < sourceMeshes.Length; index++)
            {
                if (ownsSourceMeshes[index] && sourceMeshes[index] != null)
                {
                    DestroyImmediate(sourceMeshes[index]);
                }
            }
        }

        ownsSourceMeshes = null;
        sourceMeshes = null;
        sourceMaterials = null;
        cutProperties = null;
        sourceMatrices = null;
        pieceMatrices = null;
        pieces = null;
        pieceLabels = null;
        primaryPreviewPieceCount = 0;
        secondaryPreviewPieceCount = 0;
    }

    private void SetStatus(string message, MessageType type)
    {
        status = message;
        statusType = type;
    }
}
