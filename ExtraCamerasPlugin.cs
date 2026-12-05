using System;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ExtraCamerasMod
{
    public enum CustomCameraMode
    {
        VanillaOrbit = 0,
        VanillaChase = 1,
        VanillaTopDown = 2,
        FirstCarForward = 3,
        FirstCarBack = 4,
        LastCarBackward = 5,
        LastCarForward = 6,
        SideRight = 7,
        SideLeft = 8,
        RoofView = 9,
        BogieView = 10,
        TracksideFlyby = 11
    }

    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class ExtraCamerasPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.electrictrains.extracameras";
        public const string PluginName = "Extra Cameras Mod";
        public const string PluginVersion = "1.0.0";

        public const int TotalCameraCount = 12;

        private static ExtraCamerasPlugin _instance;
        private Harmony _harmony;

        // Config entries
        private ConfigEntry<KeyCode> _nextCameraKey;
        private ConfigEntry<KeyCode> _prevCameraKey;
        private ConfigEntry<KeyCode> _resetOffsetKey;
        private ConfigEntry<KeyCode> _toggleMenuKey;
        private ConfigEntry<bool> _showToastOnSwitch;
        private ConfigEntry<float> _sideViewDistance;
        private ConfigEntry<float> _sideViewHeight;
        private ConfigEntry<float> _cabHeight;
        private ConfigEntry<float> _defaultFov;
        private ConfigEntry<float> _drawDistance;
        private ConfigEntry<float> _positionSmoothTime;
        private ConfigEntry<float> _rotationSmoothSpeed;

        // Harmony fast field accessors
        private static readonly AccessTools.FieldRef<CameraControl, Camera> CcCamera =
            AccessTools.FieldRefAccess<CameraControl, Camera>("camera");

        private static readonly AccessTools.FieldRef<CameraControl, int> CcCameraCur =
            AccessTools.FieldRefAccess<CameraControl, int>("cameracur");

        private static readonly AccessTools.FieldRef<CameraControl, int> CcCameraPointCur =
            AccessTools.FieldRefAccess<CameraControl, int>("camerapointcur");

        private static readonly AccessTools.FieldRef<CameraControl, DisableFarObjects> CcDisableFar =
            AccessTools.FieldRefAccess<CameraControl, DisableFarObjects>("disablefarobjects");

        private static readonly AccessTools.FieldRef<controls, DisableFarObjects> CtrlDisableFar =
            AccessTools.FieldRefAccess<controls, DisableFarObjects>("disablefarobjects");

        // Per-mode interactive offsets
        private static float _yawOffset;
        private static float _pitchOffset;
        private static float _fovOffset;
        private static float _sideDistOffset;
        private static float _heightOffset;

        // Smoothing & flyby state
        private static Vector3 _smoothVelocity = Vector3.zero;
        private static Vector3 _flybyAnchorPos = Vector3.zero;
        private static bool _flybyAnchorInitialized;
        private static bool _menuVisible;
        private static Rect _menuRect = new Rect(18f, 120f, 275f, 495f);

        private void Awake()
        {
            _instance = this;

            _nextCameraKey = Config.Bind("Hotkeys", "NextCameraKey", KeyCode.RightBracket,
                "Клавиша переключения на следующий вид камеры");
            _prevCameraKey = Config.Bind("Hotkeys", "PrevCameraKey", KeyCode.LeftBracket,
                "Клавиша переключения на предыдущий вид камеры");
            _resetOffsetKey = Config.Bind("Hotkeys", "ResetCameraOffsetKey", KeyCode.Backslash,
                "Сбросить смещение угла/зума текущей камеры (или переставить камеру проезда)");
            _toggleMenuKey = Config.Bind("Hotkeys", "ToggleMenuKey", KeyCode.F7,
                "Открыть/закрыть быстрое меню выбора камер");

            _showToastOnSwitch = Config.Bind("UI", "ShowToastOnSwitch", true,
                "Показывать название камеры на экране при переключении");

            _sideViewDistance = Config.Bind("Camera", "SideViewDistance", 28f,
                new ConfigDescription("Базовое расстояние боковой камеры от вагона", new AcceptableValueRange<float>(8f, 80f)));
            _sideViewHeight = Config.Bind("Camera", "SideViewHeight", 5.5f,
                new ConfigDescription("Базовая высота боковой камеры", new AcceptableValueRange<float>(1.5f, 25f)));
            _cabHeight = Config.Bind("Camera", "CabHeight", 4.5f,
                new ConfigDescription("Высота камеры кабины/хвоста над уровнем пути", new AcceptableValueRange<float>(2f, 12f)));
            _defaultFov = Config.Bind("Camera", "DefaultFov", 55f,
                new ConfigDescription("Угол обзора (FOV) по умолчанию для новых камер", new AcceptableValueRange<float>(25f, 80f)));
            _drawDistance = Config.Bind("Camera", "DrawDistance", 1200f,
                new ConfigDescription("Дальность прорисовки (farClipPlane и загрузка тайлов)", new AcceptableValueRange<float>(400f, 3600f)));
            _positionSmoothTime = Config.Bind("Camera", "PositionSmoothTime", 0.06f,
                new ConfigDescription("Плавность следования позиции камеры", new AcceptableValueRange<float>(0.01f, 0.4f)));
            _rotationSmoothSpeed = Config.Bind("Camera", "RotationSmoothSpeed", 14f,
                new ConfigDescription("Скорость сглаживания поворота камеры", new AcceptableValueRange<float>(2f, 40f)));

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(ExtraCamerasPlugin));

            Logger.LogInfo($"{PluginName} {PluginVersion} загружен. Всего камер: {TotalCameraCount}.");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }

        private void Update()
        {
            if (Input.GetKeyDown(_toggleMenuKey.Value))
            {
                _menuVisible = !_menuVisible;
            }

            if (_menuVisible)
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }

            if (Time.timeScale == 0f)
            {
                return;
            }

            if (Input.GetKeyDown(_nextCameraKey.Value))
            {
                CycleCamera(1);
            }
            else if (Input.GetKeyDown(_prevCameraKey.Value))
            {
                CycleCamera(-1);
            }
            else if (Input.GetKeyDown(_resetOffsetKey.Value))
            {
                ResetCurrentOffsets();
            }
        }

        private void OnGUI()
        {
            if (!_menuVisible)
            {
                return;
            }

            GUI.depth = -100;
            _menuRect.x = Mathf.Clamp(_menuRect.x, 0f, Mathf.Max(0f, Screen.width - _menuRect.width));
            _menuRect.y = Mathf.Clamp(_menuRect.y, 0f, Mathf.Max(0f, Screen.height - _menuRect.height));
            _menuRect = GUI.Window(94821, _menuRect, DrawCameraMenuWindow, "Камеры (F7)");
        }

        private void DrawCameraMenuWindow(int windowId)
        {
            controls ctrl = controls.CTRL;
            CameraControl cc = ctrl != null ? ctrl.cameracontrol : null;
            int activeCam = cc != null ? CcCameraCur(cc) : -1;

            GUILayout.BeginVertical();
            for (int i = 0; i < TotalCameraCount; i++)
            {
                string label = GetCameraDisplayName(i);
                bool isActive = i == activeCam;
                GUI.color = isActive ? new Color(0.55f, 1f, 0.65f) : Color.white;
                if (GUILayout.Button(isActive ? $"▶ {label}" : label, GUILayout.Height(26f)))
                {
                    SelectCamera(i);
                }
            }
            GUI.color = Color.white;

            GUILayout.Space(8f);
            float curDist = _drawDistance.Value;
            GUILayout.Label($"Дальность прорисовки: {Mathf.RoundToInt(curDist)}");
            float newDist = GUILayout.HorizontalSlider(curDist, 400f, 3600f);
            if (!Mathf.Approximately(newDist, curDist))
            {
                _drawDistance.Value = Mathf.Round(newDist / 50f) * 50f;
                if (cc != null)
                {
                    ApplyDrawDistance(cc, forceTileRefresh: true);
                }
            }

            GUILayout.Space(6f);
            if (GUILayout.Button($"Сбросить ракурс ({_resetOffsetKey.Value})", GUILayout.Height(24f)))
            {
                ResetCurrentOffsets();
            }
            GUILayout.EndVertical();

            GUI.DragWindow(new Rect(0f, 0f, 10000f, 22f));
        }

        private static void CycleCamera(int delta)
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null || ctrl.cameracontrol == null)
            {
                return;
            }

            int next = (ctrl.cameracur + delta) % TotalCameraCount;
            if (next < 0)
            {
                next += TotalCameraCount;
            }

            SelectCamera(next);
        }

        private static void SelectCamera(int cameraIndex)
        {
            controls ctrl = controls.CTRL;
            if (ctrl == null || ctrl.cameracontrol == null)
            {
                return;
            }

            cameraIndex = ((cameraIndex % TotalCameraCount) + TotalCameraCount) % TotalCameraCount;
            ctrl.cameracur = cameraIndex;
            ctrl.cameracontrol.set_camera(cameraIndex);

            DisableFarObjects dfo = CtrlDisableFar(ctrl);
            if (dfo != null)
            {
                dfo.set_update_during_camera_change();
            }

            ShowCameraToast(cameraIndex);
        }

        private static void ResetCurrentOffsets()
        {
            _yawOffset = 0f;
            _pitchOffset = 0f;
            _fovOffset = 0f;
            _sideDistOffset = 0f;
            _heightOffset = 0f;
            _flybyAnchorInitialized = false;

            controls ctrl = controls.CTRL;
            if (ctrl != null && ctrl.cameracontrol != null && CcCameraCur(ctrl.cameracontrol) >= 3)
            {
                UpdateCustomCamera(ctrl.cameracontrol, instant: true);
            }
        }

        private static void ShowCameraToast(int cameraIndex)
        {
            if (_instance == null || !_instance._showToastOnSwitch.Value)
            {
                return;
            }

            if (ScreenMessages.SM != null)
            {
                ScreenMessages.SM.AddScreenMessage($"Камера: {GetCameraDisplayName(cameraIndex)}", 0, 2.2f, add_to_message_history: false);
            }
        }

        public static string GetCameraDisplayName(int cameraIndex)
        {
            switch ((CustomCameraMode)cameraIndex)
            {
                case CustomCameraMode.VanillaOrbit: return "Стандартная (Орбита)";
                case CustomCameraMode.VanillaChase: return "За составом (Перспектива)";
                case CustomCameraMode.VanillaTopDown: return "Вид сверху";
                case CustomCameraMode.FirstCarForward: return "1-й вагон (Вперёд)";
                case CustomCameraMode.FirstCarBack: return "1-й вагон (Вдоль состава)";
                case CustomCameraMode.LastCarBackward: return "Последний вагон (Назад)";
                case CustomCameraMode.LastCarForward: return "Последний вагон (Вперёд)";
                case CustomCameraMode.SideRight: return "Сбоку справа";
                case CustomCameraMode.SideLeft: return "Сбоку слева";
                case CustomCameraMode.RoofView: return "С крыши";
                case CustomCameraMode.BogieView: return "У колёсной пары";
                case CustomCameraMode.TracksideFlyby: return "Проезд мимо (Сбоку пути)";
                default: return $"Камера #{cameraIndex}";
            }
        }

        // ---------------- Harmony Patches ----------------

        [HarmonyPatch(typeof(controls), "switchcamera")]
        [HarmonyPrefix]
        private static bool SwitchCameraPrefix(controls __instance)
        {
            int next = (__instance.cameracur + 1) % TotalCameraCount;
            __instance.cameracur = next;
            if (__instance.cameracontrol != null)
            {
                __instance.cameracontrol.set_camera(next);
            }

            DisableFarObjects dfo = CtrlDisableFar(__instance);
            if (dfo != null)
            {
                dfo.set_update_during_camera_change();
            }

            ShowCameraToast(next);
            return false;
        }

        [HarmonyPatch(typeof(CameraControl), "set_camera")]
        [HarmonyPrefix]
        private static bool SetCameraPrefix(CameraControl __instance, int setcamera)
        {
            if (setcamera < 3)
            {
                return true;
            }

            CcCameraCur(__instance) = setcamera;

            Camera cam = CcCamera(__instance);
            if (cam != null)
            {
                cam.nearClipPlane = 0.35f;
            }
            ApplyDrawDistance(__instance, forceTileRefresh: false);

            _yawOffset = 0f;
            _pitchOffset = 0f;
            _fovOffset = 0f;
            _sideDistOffset = 0f;
            _heightOffset = 0f;
            _smoothVelocity = Vector3.zero;
            _flybyAnchorInitialized = false;

            if (PathAnalizer.PA != null && PathAnalizer.PA.metroOnMap && __instance.train != null)
            {
                MainTrain t = __instance.train;
                __instance.underground = Mathf.Max(
                    PathAnalizer.PA.underground[t.cur],
                    PathAnalizer.PA.underground[t.points_passed[t.points_passed_cur]],
                    PathAnalizer.PA.underground[t.points_passed[t.sec_point]]);
                __instance.underground_last = __instance.underground;
                if (controls.CTRL != null)
                {
                    controls.CTRL.SetFogDistance();
                }
            }
            else if (__instance.transparentMaterial != null)
            {
                for (int i = 0; i < __instance.transparentMaterialSet; i++)
                {
                    if (__instance.transparentMaterial[i] != null)
                    {
                        __instance.transparentMaterial[i].SetFloat("_DistanceMultiplier", 40f);
                    }
                }
            }

            UpdateCustomCamera(__instance, instant: true);
            return false;
        }

        [HarmonyPatch(typeof(CameraControl), "set_camera")]
        [HarmonyPostfix]
        private static void SetCameraPostfix(CameraControl __instance)
        {
            ApplyDrawDistance(__instance, forceTileRefresh: false);
        }

        private static void ApplyDrawDistance(CameraControl cc, bool forceTileRefresh)
        {
            if (cc == null || _instance == null)
            {
                return;
            }

            float farDist = _instance._drawDistance.Value;
            Camera cam = CcCamera(cc);
            if (cam != null)
            {
                cam.farClipPlane = farDist;
            }

            DisableFarObjects dfo = CcDisableFar(cc);
            if (dfo != null)
            {
                dfo.dist = Mathf.Clamp(farDist / 300f, 1.5f, 12f);
                if (forceTileRefresh)
                {
                    dfo.set_update_during_camera_change();
                }
            }
        }

        [HarmonyPatch(typeof(CameraControl), "setcamparams")]
        [HarmonyPrefix]
        private static bool SetCamParamsPrefix(
            CameraControl __instance,
            float angle_value,
            float height_value,
            float zoom_value,
            bool offsetparams,
            bool reset_to_default_params)
        {
            int cur = CcCameraCur(__instance);
            if (cur < 3)
            {
                return true;
            }

            if (reset_to_default_params)
            {
                _yawOffset = 0f;
                _pitchOffset = 0f;
                _fovOffset = 0f;
                _sideDistOffset = 0f;
                _heightOffset = 0f;
                return false;
            }

            if (!offsetparams)
            {
                return false;
            }

            CustomCameraMode mode = (CustomCameraMode)cur;
            if (mode == CustomCameraMode.SideRight || mode == CustomCameraMode.SideLeft)
            {
                _yawOffset = Mathf.Clamp(_yawOffset + angle_value * 35f, -75f, 75f);
                _heightOffset = Mathf.Clamp(_heightOffset - height_value * 0.08f, -3.5f, 20f);
                _sideDistOffset = Mathf.Clamp(_sideDistOffset + zoom_value * 1.5f, -18f, 55f);
            }
            else
            {
                _yawOffset = Mathf.Clamp(_yawOffset + angle_value * 40f, -140f, 140f);
                _pitchOffset = Mathf.Clamp(_pitchOffset - height_value * 0.35f, -45f, 45f);
                _fovOffset = Mathf.Clamp(_fovOffset + zoom_value * 1.2f, -30f, 25f);
            }

            return false;
        }

        [HarmonyPatch(typeof(CameraControl), "FixedUpdate")]
        [HarmonyPrefix]
        private static bool FixedUpdatePrefix(CameraControl __instance)
        {
            int cur = CcCameraCur(__instance);
            if (cur < 3)
            {
                return true;
            }

            UpdateCustomCamera(__instance, instant: false);
            return false;
        }

        [HarmonyPatch(typeof(CameraControl), "FixedUpdate")]
        [HarmonyPostfix]
        private static void FixedUpdatePostfix(CameraControl __instance)
        {
            ApplyDrawDistance(__instance, forceTileRefresh: false);
        }

        // ---------------- Camera Math ----------------

        private static void UpdateCustomCamera(CameraControl cc, bool instant)
        {
            if (cc == null || cc.train == null)
            {
                return;
            }

            MainTrain train = cc.train;
            if (train.wagon == null || train.Real_wagon_count <= 0)
            {
                return;
            }

            if (train.train_collided)
            {
                cc.curpos = cc.transform.position;
                return;
            }

            if (PathAnalizer.PA != null && PathAnalizer.PA.metroOnMap)
            {
                cc.underground = Mathf.Max(
                    PathAnalizer.PA.underground[train.cur],
                    PathAnalizer.PA.underground[train.points_passed[train.points_passed_cur]],
                    PathAnalizer.PA.underground[train.points_passed[train.sec_point]]);
                cc.underground = Mathf.Lerp(cc.underground_last, cc.underground, Time.deltaTime * 0.2f);
                cc.underground_last = cc.underground;
                if (controls.CTRL != null)
                {
                    controls.CTRL.SetFogDistance();
                }
            }

            int modeInt = CcCameraCur(cc);
            CustomCameraMode mode = (CustomCameraMode)modeInt;
            int targetIdx = GetTargetWagonIndex(cc, train);

            float defaultFov = _instance != null ? _instance._defaultFov.Value : 55f;
            float sideDist = (_instance != null ? _instance._sideViewDistance.Value : 28f) + _sideDistOffset;
            float sideHeight = (_instance != null ? _instance._sideViewHeight.Value : 5.5f) + _heightOffset;
            float cabHeight = _instance != null ? _instance._cabHeight.Value : 4.5f;

            Vector3 desiredPos;
            Vector3 lookTarget;
            float desiredFov = Mathf.Clamp(defaultFov + _fovOffset, 22f, 85f);

            // In Electric Trains, wagon[i].transform.forward (+Z) points from front bogie toward rear bogie (tail).
            // So -wagon[i].transform.forward is the forward direction of travel toward the head.
            switch (mode)
            {
                case CustomCameraMode.FirstCarForward:
                {
                    Transform w = GetWagonTransform(train, 0);
                    float firstAxis = GetFirstAxis(train, 0);
                    Vector3 fwd = -w.forward;
                    Vector3 up = w.up;

                    desiredPos = w.position + fwd * (firstAxis + 1.2f) + up * cabHeight;
                    Vector3 lookDir = Quaternion.AngleAxis(_yawOffset, up) *
                                      Quaternion.AngleAxis(_pitchOffset, Vector3.Cross(up, fwd).normalized) *
                                      fwd;
                    lookTarget = desiredPos + lookDir * 120f - up * 2.5f;
                    cc.curpos = w.position;
                    break;
                }

                case CustomCameraMode.FirstCarBack:
                {
                    Transform w = GetWagonTransform(train, 0);
                    float firstAxis = GetFirstAxis(train, 0);
                    Vector3 back = w.forward;
                    Vector3 right = w.right;
                    Vector3 up = w.up;

                    desiredPos = w.position - back * (firstAxis * 0.2f) + up * (cabHeight + 3.2f) - right * 4.5f;
                    Vector3 lookDir = Quaternion.AngleAxis(_yawOffset, up) *
                                      Quaternion.AngleAxis(_pitchOffset, right) *
                                      back;
                    lookTarget = desiredPos + lookDir * 120f - up * 6f;
                    cc.curpos = w.position;
                    break;
                }

                case CustomCameraMode.LastCarBackward:
                {
                    int lastIdx = train.Real_wagon_count - 1;
                    Transform w = GetWagonTransform(train, lastIdx);
                    float secondAxis = GetSecondAxis(train, lastIdx);
                    Vector3 back = w.forward;
                    Vector3 up = w.up;

                    desiredPos = w.position + back * (secondAxis + train.last_axis_distance + 1.5f) + up * cabHeight;
                    Vector3 lookDir = Quaternion.AngleAxis(_yawOffset, up) *
                                      Quaternion.AngleAxis(_pitchOffset, w.right) *
                                      back;
                    lookTarget = desiredPos + lookDir * 120f - up * 2.5f;
                    cc.curpos = w.position;
                    break;
                }

                case CustomCameraMode.LastCarForward:
                {
                    int lastIdx = train.Real_wagon_count - 1;
                    Transform w = GetWagonTransform(train, lastIdx);
                    float secondAxis = GetSecondAxis(train, lastIdx);
                    Vector3 fwd = -w.forward;
                    Vector3 up = w.up;

                    desiredPos = w.position - fwd * (secondAxis + train.last_axis_distance + 9f) + up * (cabHeight + 5.5f);
                    Vector3 lookDir = Quaternion.AngleAxis(_yawOffset, up) *
                                      Quaternion.AngleAxis(_pitchOffset, Vector3.Cross(up, fwd).normalized) *
                                      fwd;
                    lookTarget = desiredPos + lookDir * 120f - up * 5.5f;
                    cc.curpos = w.position;
                    break;
                }

                case CustomCameraMode.SideRight:
                case CustomCameraMode.SideLeft:
                {
                    Transform w = GetWagonTransform(train, targetIdx);
                    Vector3 midPos = GetWagonMidpoint(train, targetIdx, w);
                    Vector3 up = w.up;
                    float sideSign = mode == CustomCameraMode.SideRight ? -1f : 1f;

                    Vector3 radialDir = Quaternion.AngleAxis(_yawOffset, up) * (w.right * sideSign);
                    desiredPos = midPos + radialDir * sideDist + up * sideHeight;
                    lookTarget = midPos + up * 3.2f;
                    desiredFov = Mathf.Clamp(defaultFov - 8f, 25f, 75f);
                    cc.curpos = midPos;
                    break;
                }

                case CustomCameraMode.RoofView:
                {
                    Transform w = GetWagonTransform(train, targetIdx);
                    Vector3 midPos = GetWagonMidpoint(train, targetIdx, w);
                    Vector3 fwd = -w.forward;
                    Vector3 up = w.up;

                    desiredPos = midPos + up * 9.5f;
                    Vector3 lookDir = Quaternion.AngleAxis(_yawOffset, up) *
                                      Quaternion.AngleAxis(_pitchOffset, Vector3.Cross(up, fwd).normalized) *
                                      fwd;
                    lookTarget = desiredPos + lookDir * 110f - up * 5f;
                    cc.curpos = midPos;
                    break;
                }

                case CustomCameraMode.BogieView:
                {
                    Transform w = GetWagonTransform(train, targetIdx);
                    Vector3 fwd = -w.forward;
                    Vector3 up = w.up;
                    Vector3 right = w.right;

                    desiredPos = w.position - right * 5.8f + up * 1.9f + fwd * 4.5f;
                    Vector3 baseTarget = w.position - w.forward * 4.5f + up * 1.6f;
                    Vector3 offsetDir = Quaternion.AngleAxis(_yawOffset, up) *
                                        Quaternion.AngleAxis(_pitchOffset, right) *
                                        (baseTarget - desiredPos);
                    lookTarget = desiredPos + offsetDir;
                    desiredFov = Mathf.Clamp(defaultFov - 5f + _fovOffset, 22f, 80f);
                    cc.curpos = w.position;
                    break;
                }

                case CustomCameraMode.TracksideFlyby:
                {
                    Transform head = GetWagonTransform(train, 0);
                    Transform mid = GetWagonTransform(train, targetIdx);
                    Vector3 midPos = GetWagonMidpoint(train, targetIdx, mid);

                    if (!_flybyAnchorInitialized)
                    {
                        Vector3 ahead = -head.forward * 75f;
                        Vector3 side = -head.right * 18f;
                        _flybyAnchorPos = head.position + ahead + side + Vector3.up * 5.5f;
                        _flybyAnchorInitialized = true;
                    }

                    desiredPos = _flybyAnchorPos;
                    lookTarget = midPos + Vector3.up * 3.0f;
                    cc.curpos = midPos;
                    break;
                }

                default:
                    return;
            }

            Quaternion desiredRot = Quaternion.LookRotation((lookTarget - desiredPos).normalized, Vector3.up);

            if (instant || mode == CustomCameraMode.TracksideFlyby)
            {
                cc.transform.position = desiredPos;
                _smoothVelocity = Vector3.zero;
            }
            else
            {
                float smoothTime = _instance != null ? _instance._positionSmoothTime.Value : 0.06f;
                cc.transform.position = Vector3.SmoothDamp(cc.transform.position, desiredPos, ref _smoothVelocity, smoothTime);
            }

            if (instant)
            {
                cc.transform.rotation = desiredRot;
            }
            else
            {
                float rotSpeed = _instance != null ? _instance._rotationSmoothSpeed.Value : 14f;
                cc.transform.rotation = Quaternion.Slerp(cc.transform.rotation, desiredRot, Mathf.Clamp01(Time.fixedDeltaTime * rotSpeed));
            }

            Camera cam = CcCamera(cc);
            if (cam != null)
            {
                cam.fieldOfView = desiredFov;
            }
        }

        private static int GetTargetWagonIndex(CameraControl cc, MainTrain train)
        {
            int count = train.Real_wagon_count;
            int pointCur = CcCameraPointCur(cc);
            switch (pointCur)
            {
                case 0:
                    return Mathf.Clamp(count >> 1, 0, count - 1);
                case 1:
                    return 0;
                case 2:
                    return Mathf.Clamp(count - 1, 0, count - 1);
                case 3:
                    return Mathf.Clamp(train.disconnect_index, 0, count - 1);
                default:
                    return Mathf.Clamp(count >> 1, 0, count - 1);
            }
        }

        private static Transform GetWagonTransform(MainTrain train, int index)
        {
            int safeIndex = Mathf.Clamp(index, 0, train.Real_wagon_count - 1);
            return train.wagon[safeIndex].transform;
        }

        private static float GetFirstAxis(MainTrain train, int index)
        {
            if (train.first_axis_distance != null && index >= 0 && index < train.first_axis_distance.Length)
            {
                return train.first_axis_distance[index];
            }
            return 4f;
        }

        private static float GetSecondAxis(MainTrain train, int index)
        {
            if (train.second_axis_distance != null && index >= 0 && index < train.second_axis_distance.Length)
            {
                return train.second_axis_distance[index];
            }
            return 14f;
        }

        private static Vector3 GetWagonMidpoint(MainTrain train, int index, Transform w)
        {
            return w.position + w.forward * (GetSecondAxis(train, index) * 0.5f);
        }
    }
}
