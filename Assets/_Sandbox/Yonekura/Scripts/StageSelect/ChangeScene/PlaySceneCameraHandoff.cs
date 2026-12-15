//using System.Collections;
//using UnityEngine;

///// <summary>
///// PlaySceneで遷移用カメラからPlayerCameraへ表示を切り替える。
///// </summary>
//public class PlaySceneCameraHandoff : MonoBehaviour
//{
//    [Header("通常カメラ")]
//    [Tooltip("PlaySceneで使用するプレイヤー追従カメラを設定します。")]
//    [SerializeField]
//    private PlayerCamera playerCamera;

//    [Header("到着演出")]
//    [Tooltip("遷移用カメラが減速する時間です。")]
//    [SerializeField, Min(0.1f)]
//    private float arrivalDuration = 1.2f;

//    private IEnumerator Start()
//    {
//        if (playerCamera == null)
//        {
//            Debug.LogError("PlayerCameraを設定してください。", this);
//            yield break;
//        }

//        Camera targetCamera = playerCamera.GetComponent<Camera>();

//        if (targetCamera == null)
//        {
//            Debug.LogError("PlayerCameraにCameraがありません。", this);
//            yield break;
//        }

//        // 通常カメラは表示せず、追従処理だけ動かしておく。
//        targetCamera.enabled = false;

//        AudioListener targetAudioListener =
//            playerCamera.GetComponent<AudioListener>();

//        if (targetAudioListener != null)
//            targetAudioListener.enabled = false;

//        // PlayerCameraの初期化と追従位置の更新を待つ。
//        yield return null;

//        StageCameraTransitionController transitionCamera =
//            StageCameraTransitionController.Instance;

//        if (transitionCamera == null)
//        {
//            Debug.LogError("引き継いだカメラが見つかりません。", this);

//            targetCamera.enabled = true;

//            if (targetAudioListener != null)
//                targetAudioListener.enabled = true;

//            yield break;
//        }

//        // PlayerCameraの位置まで移動し、到着したら表示を切り替える。
//        transitionCamera.BeginArrival(
//            playerCamera.transform,
//            arrivalDuration,
//            () =>
//            {
//                transitionCamera.FinishAndDestroy();

//                targetCamera.enabled = true;

//                if (targetAudioListener != null)
//                    targetAudioListener.enabled = true;
//            });
//    }
//}



using System.Collections;
using UnityEngine;

/// <summary>
/// PlaySceneで遷移用カメラからPlayerCameraへ表示を切り替える。
/// </summary>
public class PlaySceneCameraHandoff : MonoBehaviour
{
    [Header("通常カメラ")]
    [Tooltip("PlaySceneで使用するプレイヤー追従カメラを設定します。")]
    [SerializeField]
    private PlayerCamera playerCamera;

    private IEnumerator Start()
    {
        if (playerCamera == null)
        {
            Debug.LogError("PlayerCameraを設定してください。", this);
            yield break;
        }

        Camera targetCamera = playerCamera.GetComponent<Camera>();

        if (targetCamera == null)
        {
            Debug.LogError("PlayerCameraにCameraがありません。", this);
            yield break;
        }

        // 通常カメラは表示せず、追従処理だけ動かしておく。
        targetCamera.enabled = false;

        AudioListener targetAudioListener =
            playerCamera.GetComponent<AudioListener>();

        if (targetAudioListener != null)
            targetAudioListener.enabled = false;

        // PlayerCameraの初期化と追従位置の更新を待つ。
        yield return null;

        StageCameraTransitionController transitionCamera =
            StageCameraTransitionController.Instance;

        if (transitionCamera == null)
        {
            Debug.LogError("引き継いだカメラが見つかりません。", this);

            targetCamera.enabled = true;

            if (targetAudioListener != null)
                targetAudioListener.enabled = true;

            yield break;
        }

        // PlayerCameraの位置と向きを即座に反映する。
        playerCamera.transform.SetPositionAndRotation(
            playerCamera.transform.position,
            playerCamera.transform.rotation);

        // 遷移用カメラを破棄して通常カメラに切り替える。
        transitionCamera.FinishAndDestroy();

        targetCamera.enabled = true;

        if (targetAudioListener != null)
            targetAudioListener.enabled = true;
    }
}
