using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using HarmonyLib;
using Challenges;


public class TestMod : IModApi
{
    public void InitMod(Mod _modInstance)
    {
        Debug.Log("[APtest] Archipelago bridge loaded.");

        Harmony harmony = new Harmony("APtest.QuestHook");

        harmony.PatchAll();


        GameObject obj =
            new GameObject("APtest_Controller");

        obj.AddComponent<APConnectionTest>();

        UnityEngine.Object.DontDestroyOnLoad(obj);
    }
}
public class APConnectionTest : MonoBehaviour

{
    public static APConnectionTest Instance;
    public static bool TooltipDisplayDiagnosticArmed;
    private const string LocalHost = "127.0.0.1";
    private const int LocalPort = 38291;

    public bool deathReported = false;

    public bool deathLinkPending = false;

    // Session DeathLink enable/disable state. Initial value comes from the
    // YAML DeathLink option (via slot_data); /deathlink overrides it for
    // the rest of the session.
    public bool deathLinkEnabled = true;

    // True once deathLinkEnabled has been set from slot data or /deathlink,
    // so a later CONFIG_DEATH_LINK (e.g. reconnect) can't clobber a manual toggle.
    public bool deathLinkConfigured = false;

    public bool waitingForRespawn = false;

    // Number of "Reach Level" checks configured for this AP slot (from slot_data),
    // received via CONFIG_LEVEL_CHECKS. Defaults to 100 (suppress everywhere) until configured.
    public int configuredLevelChecks = 100;

    private const int RetryDelayMilliseconds = 2000;

    private TcpClient client;
    private NetworkStream stream;

    private bool shuttingDown = false;
    private bool connected = false;
    private string pendingGameTooltip;
    private bool tooltipTestPending = false;
    private bool tooltipTestShown = false;
    private bool tooltipTestPinned = false;
    private float tooltipTestPinnedUntil;
    private string pendingOutgoingItemTooltip;
    private bool tooltipQueueMonitorActive;
    private int tooltipQueueMonitorSample;
    private XUiC_PopupToolTip tooltipQueueMonitorController;
    private const string TooltipTestText = "Archipelago: UI test";
    private const float TooltipTestDisplaySeconds = 8f;
#pragma warning disable 0414
    private bool tooltipQueueStateLogged = false;
    private bool tooltipCountdownResultLogged = false;
    private bool tooltipAlphaDiagnosticActive = false;
    private int tooltipAlphaDiagnosticSample = 0;
    private XUiC_PopupToolTip tooltipAlphaDiagnosticController;
    private int tooltipPendingUpdateCount = 0;
    private bool tooltipPendingFalseLogged = false;
    private bool tooltipShutdownLogged = false;
    private bool tooltipPendingObservedLogged = false;
    private bool tooltipWorldAvailableLogged = false;
    private bool tooltipWorldUnavailableLogged = false;
    private bool tooltipPlayerAvailableLogged = false;
    private bool tooltipPlayerUnavailableLogged = false;
    private bool tooltipUiAvailableLogged = false;
    private bool tooltipUiUnavailableLogged = false;
#pragma warning restore 0414
    private string apSessionIdentifier;
    private string receivedItemHistoryKey;
    private bool receivedItemHistoryInitialized = false;
    private bool saveIdSent = false;
    private string sentSaveName;

    private int lastReportedLevel = -1;

    // Quest state tracking.
    //
    // The value stored here is:
    // QuestCode|QuestID|State
    //
    // We use this to detect:
    //
    // ReadyForTurnIn -> Completed
    //
    // which represents an actual physical quest completion.
    // Quest diagnostic tracking.

    // Prevents sending the same quest check more than once.


    private async void Start()
    {
        Instance = this;

        Debug.Log(
            "[APtest] APConnectionTest started."
        );

        await ConnectionLoop();
    }

    // ============================================================
    // AP ITEM RECEIPT PERSISTENCE
    // ============================================================

    private void InitializeReceivedItemHistory(string sessionIdentifier)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sessionIdentifier))
            {
                Debug.LogWarning(
                    "[APtest] Cannot initialize AP item history without a session identifier."
                );
                return;
            }

            string saveName = GamePrefs.GetString(EnumGamePrefs.GameName);

            if (string.IsNullOrWhiteSpace(saveName))
            {
                Debug.LogWarning(
                    "[APtest] Cannot initialize AP item history: active save name is not available yet."
                );

                return;
            }

            saveName = saveName.Trim();
            string historyKey = sessionIdentifier + "|" + saveName;

            if (receivedItemHistoryInitialized && receivedItemHistoryKey == historyKey)
                return;

            receivedItemIndices.Clear();
            apSessionIdentifier = sessionIdentifier;
            receivedItemHistoryKey = historyKey;
            receivedItemSavePath = Path.Combine(
                Application.persistentDataPath,
                "APtest_received_items_" +
                SanitizeSessionIdentifier(historyKey) +
                ".txt"
            );

            recipeProgressionSavePath = Path.Combine(
                Application.persistentDataPath,
                "APtest_recipe_progression_" +
                SanitizeSessionIdentifier(historyKey) +
                ".txt"
            );

            ApRecipeGate.SetStatePath(recipeProgressionSavePath);

            sentChallenges.Clear();
            challengeSavePath = Path.Combine(
                Application.persistentDataPath,
                "APtest_challenges_" +
                SanitizeSessionIdentifier(historyKey) +
                ".txt"
            );

            if (File.Exists(challengeSavePath))
            {
                foreach (string challengeLine in File.ReadAllLines(challengeSavePath))
                {
                    string trimmedChallengeName = challengeLine.Trim();

                    if (trimmedChallengeName.Length > 0)
                        sentChallenges.Add(trimmedChallengeName);
                }

                Debug.Log(
                    "[APtest] Loaded " +
                    sentChallenges.Count +
                    " previously sent AP challenge checks from disk for session " +
                    historyKey + "."
                );
            }

            if (!File.Exists(receivedItemSavePath))
            {
                File.WriteAllText(receivedItemSavePath, string.Empty);

                Debug.Log(
                    "[APtest] Created new AP item receipt history file for session " +
                    historyKey + "."
                );

                receivedItemHistoryInitialized = true;
                return;
            }

            string[] lines = File.ReadAllLines(receivedItemSavePath);
            int loadedCount = 0;

            foreach (string line in lines)
            {
                if (int.TryParse(line.Trim(), out int parsedIndex))
                {
                    receivedItemIndices.Add(parsedIndex);
                    loadedCount++;
                }
            }

            Debug.Log(
                "[APtest] Loaded " +
                loadedCount +
                " previously received AP item indices from disk for session " +
                historyKey + "."
            );

            receivedItemHistoryInitialized = true;
        }
        catch (Exception ex)
        {
            Debug.LogError(
                "[APtest] Failed to load AP item receipt history: " +
                ex.Message
            );
        }
    }

    private string SanitizeSessionIdentifier(string sessionIdentifier)
    {
        StringBuilder sanitized = new StringBuilder();
        char[] invalidCharacters = Path.GetInvalidFileNameChars();

        foreach (char character in sessionIdentifier)
        {
            bool isInvalid = false;
            foreach (char invalidCharacter in invalidCharacters)
            {
                if (character == invalidCharacter)
                {
                    isInvalid = true;
                    break;
                }
            }

            sanitized.Append(isInvalid ? '_' : character);
        }

        return sanitized.ToString();
    }

    private void SaveReceivedItemIndex(int itemIndex)
    {
        if (itemIndex < 0)
            return;

        if (!receivedItemHistoryInitialized || string.IsNullOrWhiteSpace(receivedItemSavePath))
        {
            Debug.LogWarning(
                "[APtest] Cannot save AP item index before save-scoped history is initialized."
            );

            return;
        }

        if (receivedItemIndices.Contains(itemIndex))
            return;

        receivedItemIndices.Add(itemIndex);

        try
        {
            File.AppendAllText(
                receivedItemSavePath,
                itemIndex + "\n"
            );
        }
        catch (Exception ex)
        {
            Debug.LogError(
                "[APtest] Failed to save AP item index " +
                itemIndex +
                ": " +
                ex.Message
            );
        }
    }


    private async Task ConnectionLoop()
    {
        while (!shuttingDown)
        {
            if (!connected)
            {
                await TryConnect();
            }

            if (connected)
            {
                try
                {
                    await ReceiveMessages();
                }
                catch (Exception ex)
                {
                    Debug.LogError(
                        "[APtest] Connection error: " +
                        ex.Message
                    );
                }

                Disconnect();
            }

            if (!shuttingDown)
            {
                await Task.Delay(
                    RetryDelayMilliseconds
                );
            }
        }
    }


    private async Task TryConnect()
    {
        Debug.Log(
            "[APtest] Attempting to connect to local Archipelago client..."
        );

        TcpClient newClient = null;

        try
        {
            newClient = new TcpClient();

            await newClient.ConnectAsync(
                LocalHost,
                LocalPort
            );

            if (shuttingDown)
            {
                newClient.Close();
                return;
            }

            client = newClient;
            stream = client.GetStream();
            connected = true;

            Debug.Log(
                "[APtest] Client connection received."
            );

            await SendGameSaveIdIfAvailable();

            await SendBridgeMessage(
                "GAME_HELLO"
            );

            await SendBridgeMessage(
                "GAME_STATUS:READY"
            );

            await SendGameSaveIdIfAvailable();


            // Re-check current level after reconnecting.
            // Do not reset lastReportedLevel, because it lets us
            // detect levels gained while disconnected.
            ReportCurrentLevel();

        }
        catch (SocketException)
        {
            newClient?.Close();

            Debug.Log(
                "[APtest] Archipelago client not available. " +
                "Will retry in " +
                (RetryDelayMilliseconds / 1000) +
                " seconds."
            );
        }
        catch (Exception ex)
        {
            newClient?.Close();

            Debug.LogError(
                "[APtest] Connection attempt failed: " +
                ex.Message
            );
        }
    }

    private void Update()
    {
        if (shuttingDown)
            return;

        string currentSaveName = GamePrefs.GetString(EnumGamePrefs.GameName);

        if (
            connected &&
            saveIdSent &&
            !string.IsNullOrWhiteSpace(currentSaveName) &&
            !string.Equals(
                sentSaveName,
                currentSaveName.Trim(),
                StringComparison.Ordinal
            )
        )
        {
            Debug.Log(
                "[APtest] Active save changed from " +
                sentSaveName +
                " to " +
                currentSaveName.Trim() +
                "; reconnecting game bridge."
            );

            Disconnect();
        }

        if (connected && !saveIdSent)
            _ = SendGameSaveIdIfAvailable();

        if (!receivedItemHistoryInitialized && !string.IsNullOrWhiteSpace(apSessionIdentifier))
            InitializeReceivedItemHistory(apSessionIdentifier);

        TryDisplayTooltipTest();
        TryDisplayGameTooltip();
        TryDisplayOutgoingItemTooltip();
        ArchipelagoTooltipDisplayDiagnosticPatch.ProcessPendingDrawCallComparison();
        SampleTooltipQueueState();

        if (tooltipTestPinned && Time.time >= tooltipTestPinnedUntil)
        {
            EntityPlayerLocal player =
                GameManager.Instance?.World?.GetPrimaryPlayer();

            if (player != null)
            {
                Debug.Log(
                    "[AP TOOLTIP TEST] RemovePinnedTooltip cleanup executing."
                );

                GameManager.RemovePinnedTooltip(
                    player,
                    TooltipTestText
                );

                tooltipTestPinned = false;
            }
        }

        ReportCurrentLevel();

        if (waitingForRespawn)
        {
            EntityPlayerLocal player =
                GameManager.Instance?.World?.GetPrimaryPlayer();
            if (player != null && !player.IsDead())
            {
                waitingForRespawn = false;   
                deathReported = false;
        }
    }
}

    private void InspectTooltipUnityGeometry(Component labelComponent, XUi xui)
    {
        if (labelComponent == null ||
            !labelComponent.GetType().Name.Equals("UILabel", StringComparison.Ordinal))
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Unity geometry: renderer is not UILabel; type=" +
                labelComponent.GetType().FullName
            );

            return;
        }

        Debug.Log(
            "[AP TOOLTIP TEST] UILabel geometry: " +
            "position=" + FormatVector3(labelComponent.transform.position) +
            ", localPosition=" + FormatVector3(labelComponent.transform.localPosition) +
            ", localScale=" + FormatVector3(labelComponent.transform.localScale) +
            ", localRotation=" + labelComponent.transform.localRotation +
            ", width=" + GetObjectMember(labelComponent, "width") +
            ", height=" + GetObjectMember(labelComponent, "height") +
            ", pivot=" + GetObjectMember(labelComponent, "pivot") +
            ", depth=" + GetObjectMember(labelComponent, "depth") +
            ", panel=" + GetObjectMember(labelComponent, "panel") +
            ", material=" + GetObjectMember(labelComponent, "material") +
            ", shader=" + GetObjectMember(labelComponent, "shader") +
            ", layer=" + labelComponent.gameObject.layer +
            ", parent=" +
            (labelComponent.transform.parent == null ? "null" : labelComponent.transform.parent.name)
        );

        Debug.Log(
            "[AP TOOLTIP TEST] UILabel UIWidget state: " +
            "visible=" + GetObjectMember(labelComponent, "isVisible") +
            ", enabled=" + GetObjectMember(labelComponent, "enabled") +
            ", alpha=" + GetObjectMember(labelComponent, "alpha") +
            ", color=" + GetObjectMember(labelComponent, "color") +
            ", localSize=" + GetObjectMember(labelComponent, "localSize") +
            ", localCorners=" + GetObjectMember(labelComponent, "localCorners") +
            ", worldCorners=" + GetObjectMember(labelComponent, "worldCorners")
        );

        Transform current = labelComponent.transform;
        int parentDepth = 0;
        Component tooltipPanel = null;

        while (current != null && parentDepth < 12)
        {
            Component panel = FindComponentByName(current.gameObject, "UIPanel");

            if (tooltipPanel == null && panel != null)
                tooltipPanel = panel;

            Debug.Log(
                "[AP TOOLTIP TEST] UILabel parent " + parentDepth + ": " +
                "name=" + current.name +
                ", activeSelf=" + current.gameObject.activeSelf +
                ", activeInHierarchy=" + current.gameObject.activeInHierarchy +
                ", position=" + FormatVector3(current.position) +
                ", localPosition=" + FormatVector3(current.localPosition) +
                ", localScale=" + FormatVector3(current.localScale) +
                ", layer=" + current.gameObject.layer +
                ", UIPanel=" + (panel == null ? "none" : panel.GetType().FullName) +
                ", panelAlpha=" + (panel == null ? "<none>" : GetObjectMember(panel, "alpha")) +
                ", panelDepth=" + (panel == null ? "<none>" : GetObjectMember(panel, "depth")) +
                ", clipping=" + (panel == null ? "<none>" : GetObjectMember(panel, "clipping")) +
                ", clipRange=" + (panel == null ? "<none>" : GetObjectMember(panel, "clipRange"))
            );

            current = current.parent;
            parentDepth++;
        }

        Transform uiRootTransform = labelComponent.transform;

        while (uiRootTransform != null &&
               !uiRootTransform.name.Equals("UIRoot", StringComparison.Ordinal))
        {
            uiRootTransform = uiRootTransform.parent;
        }

        LogTooltipRootState(xui, uiRootTransform, labelComponent.transform);
        LogTooltipPanelAndCamera(tooltipPanel, uiRootTransform, labelComponent);
    }

    private void LogTooltipPanelAndCamera(
        Component tooltipPanel,
        Transform uiRootTransform,
        Component tooltipLabel
    )
    {
        if (tooltipPanel == null)
        {
            Debug.Log("[AP TOOLTIP TEST] Tooltip panel: null");
        }
        else
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Tooltip panel: " +
                "type=" + tooltipPanel.GetType().FullName +
                ", enabled=" + GetObjectMember(tooltipPanel, "enabled") +
                ", alpha=" + GetObjectMember(tooltipPanel, "alpha") +
                ", depth=" + GetObjectMember(tooltipPanel, "depth") +
                ", clipping=" + GetObjectMember(tooltipPanel, "clipping") +
                ", clipRange=" + GetObjectMember(tooltipPanel, "clipRange") +
                ", localScale=" + FormatVector3(tooltipPanel.transform.localScale) +
                ", lossyScale=" + FormatVector3(tooltipPanel.transform.lossyScale) +
                ", position=" + FormatVector3(tooltipPanel.transform.position) +
                ", worldCorners=" + GetObjectMember(tooltipPanel, "worldCorners") +
                ", worldCornersCount=" + GetObjectCollectionCount(tooltipPanel, "worldCorners") +
                ", drawCallsCount=" + GetObjectCollectionCount(tooltipPanel, "drawCalls") +
                ", registered=" + IsPanelRegistered(tooltipPanel) +
                ", panelListCount=" + GetStaticCollectionCount(tooltipPanel.GetType(), "list")
            );
        }

        Component uiCameraComponent =
            FindComponentInChildrenByName(uiRootTransform, "UICamera");
        Camera activeUiCamera = null;

        if (uiCameraComponent == null)
        {
            Debug.Log("[AP TOOLTIP TEST] UICamera: not found under UIRoot.");
        }
        else
        {
            Camera camera = uiCameraComponent.gameObject.GetComponent<Camera>();
            activeUiCamera = camera;
            int layer = tooltipLabel.gameObject.layer;

            Debug.Log(
                "[AP TOOLTIP TEST] UICamera: " +
                "type=" + uiCameraComponent.GetType().FullName +
                ", enabled=" + GetObjectMember(uiCameraComponent, "enabled") +
                ", active=" + uiCameraComponent.gameObject.activeInHierarchy +
                ", depth=" + (camera == null ? "<none>" : camera.depth.ToString(CultureInfo.InvariantCulture)) +
                ", orthographic=" + (camera == null ? "<none>" : camera.orthographic.ToString()) +
                ", orthographicSize=" + (camera == null ? "<none>" : camera.orthographicSize.ToString("0.000000", CultureInfo.InvariantCulture)) +
                ", nearClip=" + (camera == null ? "<none>" : camera.nearClipPlane.ToString("0.000000", CultureInfo.InvariantCulture)) +
                ", farClip=" + (camera == null ? "<none>" : camera.farClipPlane.ToString("0.000000", CultureInfo.InvariantCulture)) +
                ", viewport=" + (camera == null ? "<none>" : camera.rect.ToString()) +
                ", pixelRect=" + (camera == null ? "<none>" : camera.pixelRect.ToString()) +
                ", position=" + FormatVector3(uiCameraComponent.transform.position) +
                ", scale=" + FormatVector3(uiCameraComponent.transform.lossyScale) +
                ", cullingMask=" + (camera == null ? "<none>" : camera.cullingMask.ToString()) +
                ", tooltipLayer=" + layer +
                ", layerIncluded=" + (camera != null && (camera.cullingMask & (1 << layer)) != 0) +
                ", targetDisplay=" + (camera == null ? "<none>" : camera.targetDisplay.ToString())
            );
        }

        Transform[] descendants =
            uiRootTransform == null
                ? new Transform[0]
                : uiRootTransform.GetComponentsInChildren<Transform>(true);

        foreach (Transform descendant in descendants)
        {
            if (descendant == tooltipLabel || !descendant.gameObject.activeInHierarchy)
                continue;

            Component label = FindComponentByName(descendant.gameObject, "UILabel");

            if (label == null)
                continue;

            string text = GetObjectMember(label, "text");

            if (string.IsNullOrEmpty(text) || text == "ARCHIPELAGO: UI TEST")
                continue;

            Debug.Log(
                "[AP TOOLTIP TEST] Known active vanilla UILabel: " +
                "name=" + descendant.name +
                ", text=" + text +
                ", localScale=" + FormatVector3(descendant.localScale) +
                ", lossyScale=" + FormatVector3(descendant.lossyScale) +
                ", position=" + FormatVector3(descendant.position) +
                ", worldCorners=" + GetObjectMember(label, "worldCorners") +
                ", panel=" + GetObjectMember(label, "panel") +
                ", panelAlpha=" + GetObjectMember(GetObjectMemberObject(label, "panel"), "alpha") +
                ", panelClipping=" + GetObjectMember(GetObjectMemberObject(label, "panel"), "clipping") +
                ", depth=" + GetObjectMember(label, "depth") +
                ", layer=" + descendant.gameObject.layer +
                ", material=" + GetObjectMember(label, "material") +
                ", shader=" + GetObjectMember(label, "shader")
            );

            LogPanelRegistration(
                GetObjectMemberObject(label, "panel") as Component,
                "Known active vanilla UILabel panel"
            );

            InspectPanelDrawCall(
                GetObjectMemberObject(label, "panel") as Component,
                activeUiCamera,
                "Known active vanilla UILabel draw call"
            );

            break;
        }

        InspectPanelDrawCall(
            tooltipPanel,
            activeUiCamera,
            "Tooltip draw call"
        );
    }

    private void InspectPanelDrawCall(
        Component panel,
        Camera camera,
        string label
    )
    {
        if (panel == null)
        {
            Debug.Log("[AP TOOLTIP TEST] " + label + ": panel=null");
            return;
        }

        object drawCalls = GetObjectMemberObject(panel, "drawCalls");
        List<object> drawCallItems = GetCollectionItems(drawCalls);

        Debug.Log(
            "[AP TOOLTIP TEST] " + label + ": " +
            "drawCallsCount=" + drawCallItems.Count +
            ", drawCallsType=" + (drawCalls == null ? "null" : drawCalls.GetType().FullName)
        );

        if (drawCallItems.Count == 0)
            return;

        object drawCall = drawCallItems[0];
        Component drawCallComponent = drawCall as Component;

        if (drawCallComponent == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] " + label + ": draw call is not a Component; type=" +
                drawCall.GetType().FullName
            );

            return;
        }

        GameObject drawCallObject = drawCallComponent.gameObject;
        MeshFilter meshFilter = FindComponentByName(drawCallObject, "MeshFilter") as MeshFilter;
        Renderer renderer = FindComponentByName(drawCallObject, "MeshRenderer") as Renderer;
        Material baseMaterial =
            GetObjectMemberObject(drawCall, "baseMaterial") as Material;
        Material dynamicMaterial =
            GetObjectMemberObject(drawCall, "dynamicMaterial") as Material;
        Material rendererSharedMaterial =
            GetObjectMemberObject(renderer, "sharedMaterial") as Material;
        Material effectiveMaterial = rendererSharedMaterial ?? dynamicMaterial;

        Camera drawCallCamera =
            GetObjectMemberObject(drawCall, "manager") is Component manager
                ? GetObjectMemberObject(manager, "anchorCamera") as Camera
                : null;

        if (drawCallCamera == null)
        {
            drawCallCamera =
                GetObjectMemberObject(drawCall, "manager") is Component panelManager
                    ? GetObjectMemberObject(panelManager, "mCam") as Camera
                    : null;
        }

        Bounds rendererBounds = renderer == null ? new Bounds() : renderer.bounds;
        bool insideFrustum = false;

        Camera visibilityCamera = drawCallCamera ?? camera;

        if (renderer != null && visibilityCamera != null)
        {
            insideFrustum = GeometryUtility.TestPlanesAABB(
                GeometryUtility.CalculateFrustumPlanes(visibilityCamera),
                rendererBounds
            );
        }

        Mesh mesh = meshFilter == null ? null : meshFilter.sharedMesh;

        Debug.Log(
            "[AP TOOLTIP TEST] " + label + ": " +
            "type=" + drawCall.GetType().FullName +
            ", name=" + drawCallObject.name +
            ", activeSelf=" + drawCallObject.activeSelf +
            ", activeInHierarchy=" + drawCallObject.activeInHierarchy +
            ", enabled=" + GetObjectMember(drawCall, "enabled") +
            ", layer=" + drawCallObject.layer +
            ", depth=" + GetObjectMember(drawCall, "depthStart") +
            ".." + GetObjectMember(drawCall, "depthEnd") +
            ", renderQueue=" + GetObjectMember(drawCall, "renderQueue") +
            ", transformPosition=" + FormatVector3(drawCallObject.transform.position) +
            ", localScale=" + FormatVector3(drawCallObject.transform.localScale) +
            ", lossyScale=" + FormatVector3(drawCallObject.transform.lossyScale) +
            ", parent=" + (drawCallObject.transform.parent == null ? "null" : drawCallObject.transform.parent.name) +
            ", baseMaterial=" + baseMaterial +
            ", dynamicMaterial=" + dynamicMaterial +
            ", rendererSharedMaterial=" + rendererSharedMaterial +
            ", materialShader=" + (effectiveMaterial == null ? "null" : effectiveMaterial.shader) +
            ", materialRenderQueue=" + (effectiveMaterial == null ? "<none>" : effectiveMaterial.renderQueue.ToString(CultureInfo.InvariantCulture)) +
            ", mainTexture=" + GetObjectMember(drawCall, "mainTexture") +
            ", mesh=" + (mesh == null ? "null" : mesh.name) +
            ", vertexCount=" + (mesh == null ? -1 : mesh.vertexCount) +
            ", indexCount=" + (mesh == null ? -1 : mesh.triangles.Length) +
            ", renderer=" + (renderer == null ? "null" : renderer.GetType().FullName) +
            ", rendererEnabled=" + (renderer != null && renderer.enabled) +
            ", rendererVisible=" + (renderer != null && renderer.isVisible) +
            ", rendererBounds=" + (renderer == null ? "<none>" : rendererBounds.ToString()) +
            ", boundsMin=" + (renderer == null ? "<none>" : FormatVector3(rendererBounds.min)) +
            ", boundsMax=" + (renderer == null ? "<none>" : FormatVector3(rendererBounds.max)) +
            ", boundsCenter=" + (renderer == null ? "<none>" : FormatVector3(rendererBounds.center)) +
            ", boundsExtents=" + (renderer == null ? "<none>" : FormatVector3(rendererBounds.extents)) +
            ", insideFrustum=" + insideFrustum +
            ", camera=" + (visibilityCamera == null ? "null" : visibilityCamera.name) +
            ", cameraSource=" + (drawCallCamera == null ? "fallback" : "panel")
        );

        Debug.Log(
            "[AP TOOLTIP TEST] " + label + " UIDrawCall fields: " +
            "baseMaterial=" + GetObjectMember(drawCall, "baseMaterial") +
            ", dynamicMaterial=" + GetObjectMember(drawCall, "dynamicMaterial") +
            ", mainTexture=" + GetObjectMember(drawCall, "mainTexture") +
            ", mMaterial=" + GetObjectMember(drawCall, "mMaterial") +
            ", mDynamicMat=" + GetObjectMember(drawCall, "mDynamicMat") +
            ", mTexture=" + GetObjectMember(drawCall, "mTexture") +
            ", mShader=" + GetObjectMember(drawCall, "mShader") +
            ", shader=" + GetObjectMember(drawCall, "shader") +
            ", renderQueue=" + GetObjectMember(drawCall, "renderQueue") +
            ", mRenderQueue=" + GetObjectMember(drawCall, "mRenderQueue") +
            ", depthStart=" + GetObjectMember(drawCall, "depthStart") +
            ", depthEnd=" + GetObjectMember(drawCall, "depthEnd") +
            ", panel=" + GetObjectMember(drawCall, "panel") +
            ", manager=" + GetObjectMember(drawCall, "manager") +
            ", mRenderer=" + GetObjectMember(drawCall, "mRenderer") +
            ", mFilter=" + GetObjectMember(drawCall, "mFilter") +
            ", mMesh=" + GetObjectMember(drawCall, "mMesh") +
            ", clipping=" + GetObjectMember(drawCall, "clipTexture") +
            ", clipTexture=" + GetObjectMember(drawCall, "clipTexture") +
            ", clipCount=" + GetObjectMember(drawCall, "mClipCount") +
            ", mTextureClip=" + GetObjectMember(drawCall, "mTextureClip") +
            ", mRebuildMat=" + GetObjectMember(drawCall, "mRebuildMat") +
            ", mIsNew=" + GetObjectMember(drawCall, "mIsNew")
        );

        InspectMeshRenderer(
            renderer,
            label + " MeshRenderer",
            effectiveMaterial
        );
    }

    private void InspectMeshRenderer(
        Renderer renderer,
        string label,
        Material sharedMaterial
    )
    {
        if (renderer == null)
        {
            Debug.Log("[AP TOOLTIP TEST] " + label + ": renderer=null");
            return;
        }

        Debug.Log(
            "[AP TOOLTIP TEST] " + label + ": " +
            "type=" + renderer.GetType().FullName +
            ", sharedMaterial=" + sharedMaterial +
            ", sharedMaterialsCount=" + GetObjectCollectionCount(renderer, "sharedMaterials") +
            ", material=<not-read; getter may instantiate>" +
            ", materialName=" + (sharedMaterial == null ? "null" : sharedMaterial.name) +
            ", materialInstanceId=" + (sharedMaterial == null ? -1 : sharedMaterial.GetInstanceID()) +
            ", shader=" + (sharedMaterial == null ? "null" : sharedMaterial.shader) +
            ", shaderName=" + (sharedMaterial == null || sharedMaterial.shader == null ? "null" : sharedMaterial.shader.name) +
            ", shaderInstanceId=" + (sharedMaterial == null || sharedMaterial.shader == null ? -1 : sharedMaterial.shader.GetInstanceID()) +
            ", materialRenderQueue=" + (sharedMaterial == null ? -1 : sharedMaterial.renderQueue) +
            ", shaderRenderQueue=" + (sharedMaterial == null || sharedMaterial.shader == null ? -1 : sharedMaterial.shader.renderQueue) +
            ", sortingLayerID=" + GetObjectMember(renderer, "sortingLayerID") +
            ", sortingLayerName=" + GetObjectMember(renderer, "sortingLayerName") +
            ", sortingOrder=" + GetObjectMember(renderer, "sortingOrder") +
            ", enabled=" + renderer.enabled +
            ", isVisible=" + renderer.isVisible +
            ", layer=" + renderer.gameObject.layer +
            ", shadowCastingMode=" + GetObjectMember(renderer, "shadowCastingMode") +
            ", receiveShadows=" + GetObjectMember(renderer, "receiveShadows") +
            ", lightProbeUsage=" + GetObjectMember(renderer, "lightProbeUsage") +
            ", reflectionProbeUsage=" + GetObjectMember(renderer, "reflectionProbeUsage") +
            ", allowOcclusionWhenDynamic=" + GetObjectMember(renderer, "allowOcclusionWhenDynamic") +
            ", bounds=" + renderer.bounds
        );

        if (sharedMaterial == null)
            return;

        string[] propertyNames =
        {
            "_Color",
            "_TintColor",
            "_MainTex",
            "_MainTex_ST",
            "_Alpha",
            "_ClipRange0",
            "_ClipRange1",
            "_ClipArgs0",
            "_ClipArgs1"
        };

        foreach (string propertyName in propertyNames)
        {
            try
            {
                if (!sharedMaterial.HasProperty(propertyName))
                    continue;

                string value;

                if (propertyName == "_MainTex")
                {
                    value = Convert.ToString(sharedMaterial.GetTexture(propertyName));
                }
                else if (propertyName == "_Color" || propertyName == "_TintColor")
                {
                    value = sharedMaterial.GetColor(propertyName).ToString();
                }
                else if (propertyName.EndsWith("_ST", StringComparison.Ordinal) ||
                         propertyName.StartsWith("_Clip", StringComparison.Ordinal))
                {
                    value = sharedMaterial.GetVector(propertyName).ToString();
                }
                else
                {
                    value = sharedMaterial.GetFloat(propertyName).ToString(
                        "0.000000",
                        CultureInfo.InvariantCulture
                    );
                }

                Debug.Log(
                    "[AP TOOLTIP TEST] " + label + " material property: " +
                    propertyName + "=" + value
                );
            }
            catch (Exception ex)
            {
                Debug.Log(
                    "[AP TOOLTIP TEST] " + label + " material property: " +
                    propertyName + "=<error:" + ex.GetType().Name + ">"
                );
            }
        }
    }

    private List<object> GetCollectionItems(object value)
    {
        List<object> result = new List<object>();

        if (value is IEnumerable enumerable)
        {
            foreach (object item in enumerable)
                result.Add(item);
        }

        return result;
    }

    private Component FindComponentInChildrenByName(Transform root, string typeName)
    {
        if (root == null)
            return null;

        foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
        {
            Component component = FindComponentByName(child.gameObject, typeName);

            if (component != null)
                return component;
        }

        return null;
    }

    private bool IsPanelRegistered(Component panel)
    {
        FieldInfo listField = FindField(panel.GetType(), "list");

        if (listField == null)
            return false;

        object value = listField.GetValue(null);
        IEnumerable list = value as IEnumerable;

        if (list == null)
            return false;

        foreach (object item in list)
        {
            if (ReferenceEquals(item, panel))
                return true;
        }

        return false;
    }

    private void LogPanelRegistration(Component panel, string label)
    {
        if (panel == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] " + label + ": panel=null"
            );

            return;
        }

        Debug.Log(
            "[AP TOOLTIP TEST] " + label + ": " +
            "type=" + panel.GetType().FullName +
            ", registered=" + IsPanelRegistered(panel) +
            ", panelListCount=" + GetStaticCollectionCount(panel.GetType(), "list") +
            ", drawCallsCount=" + GetObjectCollectionCount(panel, "drawCalls") +
            ", enabled=" + GetObjectMember(panel, "enabled") +
            ", active=" + panel.gameObject.activeInHierarchy +
            ", depth=" + GetObjectMember(panel, "depth")
        );
    }

    private int GetStaticCollectionCount(Type type, string fieldName)
    {
        FieldInfo field = FindField(type, fieldName);

        if (field == null)
            return -1;

        return GetCollectionCount(field.GetValue(null));
    }

    private int GetObjectCollectionCount(object instance, string memberName)
    {
        return GetCollectionCount(GetObjectMemberObject(instance, memberName));
    }

    private int GetCollectionCount(object value)
    {
        if (value == null)
            return -1;

        ICollection collection = value as ICollection;
        return collection == null ? -1 : collection.Count;
    }

    private void LogTooltipRootState(
        XUi xui,
        Transform uiRootTransform,
        Transform labelTransform
    )
    {
        if (xui == null)
        {
            Debug.Log("[AP TOOLTIP TEST] XUi scale: null");
        }
        else
        {
            Debug.Log(
                "[AP TOOLTIP TEST] XUi scale: " +
                "local=" + FormatVector3(xui.transform.localScale) +
                ", lossy=" + FormatVector3(xui.transform.lossyScale) +
                ", parent=" +
                (xui.transform.parent == null ? "null" : xui.transform.parent.name) +
                ", active=" + xui.gameObject.activeInHierarchy
            );
        }

        if (uiRootTransform == null)
        {
            Debug.Log("[AP TOOLTIP TEST] UIRoot: not found.");
            return;
        }

        Debug.Log(
            "[AP TOOLTIP TEST] UIRoot scale: " +
            "local=" + FormatVector3(uiRootTransform.localScale) +
            ", lossy=" + FormatVector3(uiRootTransform.lossyScale) +
            ", localPosition=" + FormatVector3(uiRootTransform.localPosition) +
            ", position=" + FormatVector3(uiRootTransform.position) +
            ", parent=" +
            (uiRootTransform.parent == null ? "null" : uiRootTransform.parent.name) +
            ", active=" + uiRootTransform.gameObject.activeInHierarchy
        );

        LogTooltipRootComponents(uiRootTransform.gameObject);

        Debug.Log(
            "[AP TOOLTIP TEST] Tooltip UILabel lossyScale=" +
            FormatVector3(labelTransform.lossyScale)
        );

        Transform[] descendants =
            uiRootTransform.GetComponentsInChildren<Transform>(true);
        int loggedDescendants = 0;

        foreach (Transform descendant in descendants)
        {
            if (loggedDescendants >= 30)
                break;

            if (descendant == uiRootTransform || descendant == labelTransform)
                continue;

            Component[] components = descendant.GetComponents<Component>();
            bool relevant = false;

            foreach (Component component in components)
            {
                if (component == null)
                    continue;

                string componentName = component.GetType().Name;

                if (componentName == "UILabel" ||
                    componentName == "UIWidget" ||
                    componentName == "UIPanel" ||
                    componentName.StartsWith("XUi", StringComparison.Ordinal))
                {
                    relevant = true;
                    break;
                }
            }

            if (!relevant)
                continue;

            loggedDescendants++;

            Debug.Log(
                "[AP TOOLTIP TEST] UIRoot descendant " + loggedDescendants + ": " +
                "name=" + descendant.name +
                ", lossyScale=" + FormatVector3(descendant.lossyScale) +
                ", active=" + descendant.gameObject.activeInHierarchy +
                ", components=" + GetComponentTypeSummary(components)
            );
        }
    }

    private void LogTooltipRootComponents(GameObject root)
    {
        Component[] components = root.GetComponents<Component>();

        Debug.Log(
            "[AP TOOLTIP TEST] UIRoot components=" +
            GetComponentTypeSummary(components)
        );

        foreach (Component component in components)
        {
            if (component == null)
                continue;

            string componentName = component.GetType().Name;

            if (componentName == "UIRoot" ||
                componentName.StartsWith("UIRoot", StringComparison.Ordinal))
            {
                Debug.Log(
                    "[AP TOOLTIP TEST] UIRoot component state: type=" +
                    component.GetType().FullName +
                    ", manualHeight=" + GetObjectMember(component, "manualHeight") +
                    ", minimumHeight=" + GetObjectMember(component, "minimumHeight") +
                    ", maximumHeight=" + GetObjectMember(component, "maximumHeight") +
                    ", fit=" + GetObjectMember(component, "fit") +
                    ", scalingStyle=" + GetObjectMember(component, "scalingStyle")
                );
            }
        }
    }

    private static string GetComponentTypeSummary(Component[] components)
    {
        List<string> names = new List<string>();

        foreach (Component component in components)
        {
            if (component != null)
                names.Add(component.GetType().Name);
        }

        return string.Join(",", names.ToArray());
    }

    private Component FindComponentByName(GameObject gameObject, string typeName)
    {
        foreach (Component component in gameObject.GetComponents<Component>())
        {
            if (component != null && component.GetType().Name.Equals(typeName, StringComparison.Ordinal))
                return component;
        }

        return null;
    }

    private string GetObjectMember(object instance, string memberName)
    {
        if (instance == null)
            return "<null>";

        Type type = instance.GetType();
        PropertyInfo property = type.GetProperty(
            memberName,
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic
        );

        if (property != null && property.GetIndexParameters().Length == 0)
        {
            try
            {
                return Convert.ToString(property.GetValue(instance, null));
            }
            catch
            {
                return "<error>";
            }
        }

        FieldInfo field = FindField(type, memberName);

        if (field == null)
            return "<unavailable>";

        try
        {
            return Convert.ToString(field.GetValue(instance));
        }
        catch
        {
            return "<error>";
        }
    }

    private object GetObjectMemberObject(object instance, string memberName)
    {
        if (instance == null)
            return null;

        Type type = instance.GetType();
        PropertyInfo property = type.GetProperty(
            memberName,
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic
        );

        if (property != null && property.GetIndexParameters().Length == 0)
            return property.GetValue(instance, null);

        FieldInfo field = FindField(type, memberName);
        return field?.GetValue(instance);
    }

    private string FormatVector3(Vector3 value)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "({0:0.000000},{1:0.000000},{2:0.000000})",
            value.x,
            value.y,
            value.z
        );
    }

    public void BeginTooltipAlphaDiagnostic(XUiC_PopupToolTip popupToolTip)
    {
        tooltipAlphaDiagnosticController = popupToolTip;
        tooltipAlphaDiagnosticSample = 0;
        tooltipAlphaDiagnosticActive = true;
    }

    private void SampleTooltipAlphaDiagnostic()
    {
        if (!tooltipAlphaDiagnosticActive)
            return;

        XUiC_PopupToolTip popupToolTip = tooltipAlphaDiagnosticController;

        if (popupToolTip == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Alpha sample " +
                tooltipAlphaDiagnosticSample +
                ": controller=null"
            );

            tooltipAlphaDiagnosticActive = false;
            return;
        }

        XUiView popupView = popupToolTip.ViewComponent;

        Debug.Log(
            "[AP TOOLTIP TEST] Alpha sample " +
            tooltipAlphaDiagnosticSample +
            ": current=" + popupToolTip.textAlphaCurrent +
            ", target=" + popupToolTip.textAlphaTarget +
            ", text=" + popupToolTip.tooltipText +
            ", IsOpen=" + popupToolTip.IsOpen +
            ", ViewVisible=" + (popupView != null && popupView.IsVisible) +
            ", ViewEnabled=" + (popupView != null && popupView.Enabled) +
            ", ViewActiveInHierarchy=" +
            (popupView != null && popupView.IsActiveInHierarchy) +
            ", IsDirty=" + popupToolTip.IsDirty
        );

        tooltipAlphaDiagnosticSample++;

        if (tooltipAlphaDiagnosticSample >= 20)
        {
            tooltipAlphaDiagnosticActive = false;

            Debug.Log(
                "[AP TOOLTIP TEST] Alpha diagnostic complete; final sample=" +
                (tooltipAlphaDiagnosticSample - 1) +
                ", current=" + popupToolTip.textAlphaCurrent +
                ", target=" + popupToolTip.textAlphaTarget +
                ", text=" + popupToolTip.tooltipText
            );

            InspectTooltipTextRenderer(popupToolTip);
        }
    }

    private void InspectTooltipTextRenderer(XUiC_PopupToolTip popupToolTip)
    {
        int inspectedControllerCount = 0;

        InspectTooltipHierarchy(
            popupToolTip,
            0,
            ref inspectedControllerCount
        );

        XUiView popupView = popupToolTip.ViewComponent;
        XUiV_Label labelView = popupView as XUiV_Label;

        if (labelView == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Text renderer diagnostic: ViewComponent type=" +
                (popupView == null ? "null" : popupView.GetType().FullName) +
                ", XUiV_Label not found."
            );

            return;
        }

        FieldInfo labelField = typeof(XUiV_Label).GetField(
            "label",
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic
        );

        object label = labelField?.GetValue(labelView);

        if (label == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Text renderer diagnostic: " +
                "component=XUiV_Label, bound Text=" + labelView.Text +
                ", UILabel=null, ViewVisible=" + labelView.IsVisible +
                ", ViewEnabled=" + labelView.Enabled +
                ", ViewActiveInHierarchy=" + labelView.IsActiveInHierarchy
            );

            return;
        }

        Type labelType = label.GetType();
        PropertyInfo textProperty = labelType.GetProperty("text");
        PropertyInfo alphaProperty = labelType.GetProperty("alpha");
        PropertyInfo colorProperty = labelType.GetProperty("color");
        PropertyInfo enabledProperty = labelType.GetProperty("enabled");
        Component labelComponent = label as Component;

        Debug.Log(
            "[AP TOOLTIP TEST] Text renderer diagnostic: " +
            "component=XUiV_Label/" + labelType.FullName +
            ", bound Text=" + labelView.Text +
            ", UILabel text=" + (textProperty?.GetValue(label, null) ?? "<unavailable>") +
            ", UILabel alpha=" + (alphaProperty?.GetValue(label, null) ?? "<unavailable>") +
            ", UILabel color=" + (colorProperty?.GetValue(label, null) ?? "<unavailable>") +
            ", UILabel enabled=" + (enabledProperty?.GetValue(label, null) ?? "<unavailable>") +
            ", GameObjectActive=" +
            (labelComponent != null && labelComponent.gameObject.activeInHierarchy) +
            ", ViewVisible=" + labelView.IsVisible +
            ", ViewEnabled=" + labelView.Enabled +
            ", ViewActiveInHierarchy=" + labelView.IsActiveInHierarchy
        );
    }

    private void TryDisplayGameTooltip()
    {
        if (string.IsNullOrWhiteSpace(pendingGameTooltip))
            return;

        EntityPlayerLocal player =
            GameManager.Instance?.World?.GetPrimaryPlayer();

        if (player == null)
            return;

        LocalPlayerUI playerUI =
            LocalPlayerUI.GetUIForPlayer(player);

        if (playerUI == null || playerUI.xui == null)
            return;

        string message = pendingGameTooltip;
        pendingGameTooltip = null;

        GameManager.ShowTooltip(player, message);
    }

    private void TryDisplayTooltipTest()
    {
        if (!tooltipTestPending)
            return;

        if (!tooltipPendingObservedLogged)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Update detected tooltipTestPending=true; waiting for prerequisites."
            );

            tooltipPendingObservedLogged = true;
        }

        GameManager gameManager = GameManager.Instance;

        if (gameManager == null || gameManager.World == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Early return: GameManager or World unavailable."
            );

            return;
        }

        EntityPlayerLocal player = gameManager.World.GetPrimaryPlayer();

        if (player == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Early return: primary local player unavailable."
            );

            return;
        }

        LocalPlayerUI playerUI =
            LocalPlayerUI.GetUIForPlayer(player);

        if (playerUI == null || playerUI.xui == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Early return: LocalPlayerUI or XUi unavailable."
            );

            return;
        }

        if (tooltipTestShown)
        {
            tooltipTestPending = false;

            Debug.Log(
                "[AP TOOLTIP TEST] Pending request consumed; tooltipTestShown=true."
            );

            return;
        }

        tooltipTestPending = false;

        Debug.Log(
            "[AP TOOLTIP TEST] Tooltip test pending request consumed; prerequisites available."
        );

        XUiC_PopupToolTip popupToolTip =
            XUiC_PopupToolTip.GetInstance(playerUI.xui);

        TooltipDisplayDiagnosticArmed = true;

        Debug.Log(
            "[AP TOOLTIP TEST] Calling GameManager.ShowTooltip()."
        );

        LogTooltipTargetState(popupToolTip, "before ShowTooltip");

        GameManager.ShowTooltip(
            player,
            TooltipTestText,
            false,
            true
        );

        tooltipQueueMonitorController = popupToolTip;
        tooltipQueueMonitorSample = 0;
        tooltipQueueMonitorActive = popupToolTip != null;

        Debug.Log(
            "[AP TOOLTIP TEST] GameManager.ShowTooltip() returned."
        );

        LogTooltipTargetState(popupToolTip, "after ShowTooltip");

        tooltipTestPinned = true;
        tooltipTestPinnedUntil = Time.time + TooltipTestDisplaySeconds;

        tooltipTestShown = true;

        Debug.Log(
            "[AP TOOLTIP TEST] tooltipTestShown set true."
        );

        Debug.Log(
            "[AP TOOLTIP TEST] RemovePinnedTooltip cleanup scheduled for " +
            TooltipTestDisplaySeconds + " seconds."
        );
    }

    private void TryDisplayOutgoingItemTooltip()
    {
        if (string.IsNullOrWhiteSpace(pendingOutgoingItemTooltip))
            return;

        EntityPlayerLocal player =
            GameManager.Instance?.World?.GetPrimaryPlayer();

        if (player == null)
            return;

        LocalPlayerUI playerUI =
            LocalPlayerUI.GetUIForPlayer(player);

        if (playerUI == null || playerUI.xui == null)
            return;

        string outgoingMessage = pendingOutgoingItemTooltip;
        pendingOutgoingItemTooltip = null;

        Debug.Log(
            "[AP ITEM TRACE] OUTGOING tooltip: " + outgoingMessage
        );

        GameManager.ShowTooltip(
            player,
            outgoingMessage
        );
    }

    private void SampleTooltipQueueState()
    {
        if (!tooltipQueueMonitorActive)
            return;

        XUiC_PopupToolTip popupToolTip = tooltipQueueMonitorController;

        if (popupToolTip == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Queue sample " +
                tooltipQueueMonitorSample + ": controller=null"
            );

            tooltipQueueMonitorActive = false;
            return;
        }

        XUiView view = popupToolTip.ViewComponent;
        Transform viewTransform =
            ArchipelagoTooltipDisplayDiagnosticPatch.GetViewTransform(view);
        Component label =
            ArchipelagoTooltipDisplayDiagnosticPatch.FindComponentInChildrenByTypeName(
                viewTransform,
                "UILabel"
            );

        Debug.Log(
            "[AP TOOLTIP TEST] Queue sample " + tooltipQueueMonitorSample + ": " +
            "queueCount=" + popupToolTip.tooltipQueue.Count +
            ", tooltipText=" + popupToolTip.tooltipText +
            ", labelText=" +
            ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(label, "text") +
            ", labelAlpha=" +
            ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(label, "alpha") +
            ", labelEnabled=" +
            ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(label, "enabled") +
            ", IsOpen=" + popupToolTip.IsOpen +
            ", ViewVisible=" + (view != null && view.IsVisible) +
            ", ViewEnabled=" + (view != null && view.Enabled) +
            ", ViewActive=" + (view != null && view.IsActiveInHierarchy)
        );

        tooltipQueueMonitorSample++;

        if (tooltipQueueMonitorSample >= 12)
            tooltipQueueMonitorActive = false;
    }

    private static void LogTooltipTargetState(
        XUiC_PopupToolTip popupToolTip,
        string phase
    )
    {
        if (popupToolTip == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] Tooltip target " + phase + ": controller=null."
            );

            return;
        }

        XUiView view = popupToolTip.ViewComponent;
        Transform viewTransform =
            ArchipelagoTooltipDisplayDiagnosticPatch.GetViewTransform(view);

        Debug.Log(
            "[AP TOOLTIP TEST] Tooltip target " + phase + ": " +
            "controller=" + popupToolTip.GetType().FullName +
            ", View=" + (view == null ? "null" : view.GetType().FullName) +
            ", IsOpen=" + popupToolTip.IsOpen +
            ", ViewVisible=" + (view != null && view.IsVisible) +
            ", ViewEnabled=" + (view != null && view.Enabled) +
            ", ViewActive=" + (view != null && view.IsActiveInHierarchy) +
            ", tooltipText=" + popupToolTip.tooltipText +
            ", queueCount=" + popupToolTip.tooltipQueue.Count +
            ", viewTransform=" +
            (viewTransform == null ? "null" : viewTransform.name)
        );

        if (viewTransform == null)
            return;

        int loggedChildren = 0;

        foreach (Transform child in viewTransform.GetComponentsInChildren<Transform>(true))
        {
            if (loggedChildren >= 20)
                break;

            Component label =
                ArchipelagoTooltipDisplayDiagnosticPatch.FindComponentByTypeName(
                    child.gameObject,
                    "UILabel"
                );
            Component panel =
                ArchipelagoTooltipDisplayDiagnosticPatch.FindComponentByTypeName(
                    child.gameObject,
                    "UIPanel"
                );

            if (label == null && panel == null && child == viewTransform)
                continue;

            loggedChildren++;

            Debug.Log(
                "[AP TOOLTIP TEST] Tooltip child " + loggedChildren + " " + phase + ": " +
                "name=" + child.name +
                ", activeSelf=" + child.gameObject.activeSelf +
                ", activeInHierarchy=" + child.gameObject.activeInHierarchy +
                ", position=" + child.position +
                ", localScale=" + child.localScale +
                ", components=" + GetComponentTypeSummary(child.GetComponents<Component>()) +
                ", labelText=" +
                ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(label, "text") +
                ", labelAlpha=" +
                ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(label, "alpha") +
                ", labelEnabled=" +
                ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(label, "enabled") +
                ", panelAlpha=" +
                ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(panel, "alpha") +
                ", panelDepth=" +
                ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(panel, "depth") +
                ", panelClipping=" +
                ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(panel, "clipping") +
                ", panelClipRange=" +
                ArchipelagoTooltipDisplayDiagnosticPatch.GetReflectedMember(panel, "clipRange")
            );
        }
    }

    private void InspectTooltipHierarchy(
        XUiController controller,
        int depth,
        ref int inspectedControllerCount
    )
    {
        if (controller == null || inspectedControllerCount >= 80)
            return;

        inspectedControllerCount++;

        XUiView view = controller.ViewComponent;
        string hierarchy;

        try
        {
            hierarchy = controller.GetXuiHierarchy();
        }
        catch
        {
            hierarchy = "<unavailable>";
        }

        string indent = new string(' ', depth * 2);

        Debug.Log(
            "[AP TOOLTIP TEST] XUi child " + inspectedControllerCount +
            ": " + indent +
            "path=" + hierarchy +
            ", controller=" + controller.GetType().FullName +
            ", view=" + (view == null ? "null" : view.GetType().FullName) +
            ", IsOpen=" + controller.IsOpen +
            ", ViewVisible=" + (view != null && view.IsVisible) +
            ", ViewEnabled=" + (view != null && view.Enabled) +
            ", ViewActive=" + (view != null && view.IsActiveInHierarchy) +
            ", bindings=" + GetBindingSummary(controller)
        );

        if (view is XUiV_Label labelView)
            LogLabelRenderer(labelView, hierarchy);

        foreach (XUiController child in controller.Children)
        {
            InspectTooltipHierarchy(
                child,
                depth + 1,
                ref inspectedControllerCount
            );

            if (inspectedControllerCount >= 80)
                break;
        }
    }

    private string GetBindingSummary(XUiController controller)
    {
        if (controller.Bindings == null || controller.Bindings.bindingList.Count == 0)
            return "<none>";

        List<string> bindings = new List<string>();

        foreach (IBindingInstance binding in controller.Bindings.bindingList)
        {
            string bindingName = GetBindingMember(binding, "attribute", "Attribute", "BindingName", "bindingName");
            string bindingValue = GetBindingMember(binding, "value", "Value", "BindingValue", "bindingValue");
            bindings.Add(
                binding.GetType().Name +
                "[" + bindingName + "=" + bindingValue + "]"
            );
        }

        return string.Join(";", bindings.ToArray());
    }

    private string GetBindingMember(
        IBindingInstance binding,
        params string[] memberNames
    )
    {
        Type type = binding.GetType();

        foreach (string memberName in memberNames)
        {
            FieldInfo field = FindField(type, memberName);

            if (field != null)
                return Convert.ToString(field.GetValue(binding));

            PropertyInfo property = type.GetProperty(
                memberName,
                BindingFlags.Instance |
                BindingFlags.Public |
                BindingFlags.NonPublic
            );

            if (property != null && property.GetIndexParameters().Length == 0)
                return Convert.ToString(property.GetValue(binding, null));
        }

        return "?";
    }

    private FieldInfo FindField(Type type, string fieldName)
    {
        while (type != null)
        {
            FieldInfo field = type.GetField(
                fieldName,
                BindingFlags.Instance |
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.DeclaredOnly
            );

            if (field != null)
                return field;

            type = type.BaseType;
        }

        return null;
    }

    private void LogLabelRenderer(XUiV_Label labelView, string hierarchy)
    {
        FieldInfo labelField = FindField(typeof(XUiV_Label), "label");
        object label = labelField?.GetValue(labelView);

        if (label == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] XUiV_Label renderer: path=" + hierarchy +
                ", Text=" + labelView.Text +
                ", UILabel=null"
            );

            return;
        }

        Type labelType = label.GetType();
        string labelText = GetComponentMember(label, labelType, "text");
        string labelAlpha = GetComponentMember(label, labelType, "alpha");
        string labelColor = GetComponentMember(label, labelType, "color");
        string labelEnabled = GetComponentMember(label, labelType, "enabled");
        Component labelComponent = label as Component;

        Debug.Log(
            "[AP TOOLTIP TEST] XUiV_Label renderer: path=" + hierarchy +
            ", Text=" + labelView.Text +
            ", UILabelType=" + labelType.FullName +
            ", UILabel.text=" + labelText +
            ", UILabel.alpha=" + labelAlpha +
            ", UILabel.color=" + labelColor +
            ", UILabel.enabled=" + labelEnabled +
            ", GameObjectActive=" +
            (labelComponent != null && labelComponent.gameObject.activeInHierarchy)
        );

        if (labelComponent != null)
        {
            XUi xui = labelComponent.GetComponentInParent<XUi>();
            InspectTooltipUnityGeometry(labelComponent, xui);
        }
    }

    private string GetComponentMember(
        object component,
        Type type,
        string memberName
    )
    {
        PropertyInfo property = type.GetProperty(
            memberName,
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic
        );

        if (property != null && property.GetIndexParameters().Length == 0)
            return Convert.ToString(property.GetValue(component, null));

        FieldInfo field = FindField(type, memberName);
        return field == null
            ? "<unavailable>"
            : Convert.ToString(field.GetValue(component));
    }

    // ============================================================
    // LEVEL DETECTION
    // ============================================================

    private void ReportCurrentLevel()
    {
        if (!connected || stream == null)
            return;

        EntityPlayerLocal player =
            GameManager.Instance?.World?.GetPrimaryPlayer();

        if (player == null)
            return;

        int currentLevel =
            player.Progression?.Level ?? 0;

        if (currentLevel == lastReportedLevel)
            return;

        lastReportedLevel = currentLevel;

        _ = SendBridgeMessage(
            "GAME_LEVEL:" +
            currentLevel
        );
    }
    private void ReportCurrentLevelForced()
    {
        if (!connected || stream == null)
            return;

        EntityPlayerLocal player =
            GameManager.Instance?.World?.GetPrimaryPlayer();

        if (player == null)
            return;

        int currentLevel =
            player.Progression?.Level ?? 0;

        Debug.Log(
            "[APtest] Responding to level request: " +
            currentLevel
        );

        _ = SendBridgeMessage(
            "GAME_LEVEL:" +
            currentLevel
        );
    }
    // ============================================================
    // QUEST DETECTION
    // ============================================================



    private List<Quest> GetQuestList(
        QuestJournal journal
    )
    {
        try
        {
            var field =
                typeof(QuestJournal).GetField(
                    "quests",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Public
                );

            if (field == null)
            {
                Debug.LogError(
                    "[APtest] Could not find QuestJournal.quests field."
                );

                return null;
            }

            return field.GetValue(journal) as List<Quest>;
        }
        catch (Exception ex)
        {
            Debug.LogError(
                "[APtest] Could not read quest list: " +
                ex.Message
            );

            return null;
        }
    }




    private void CheckTierQuestCompletion(Quest quest)
    {

        if (quest.CurrentState.ToString() != "Completed")
            return;

        if (!quest.AddsProgression)
            return;


        string questID =
            SafeQuestID(quest);

        string tier = null;
        for (int i = 1; i <= 6; i++)
        {
            if (questID.Contains("tier" + i))
            {
                tier = "tier" + i;
                break;
            }
        }

        if (tier == null)
            return;

        Debug.Log(
            "[APtest] Sending quest tier check: " +
            tier
        );

        _ = SendBridgeMessage(
            "GAME_QUEST_COMPLETE:" +
            tier
        );
    }


    private string SafeQuestID(Quest quest)
    {
        try
        {
            return quest.ID ?? "(null)";
        }
        catch
        {
            return "(error)";
        }
    }
    private string SafeQuestName(Quest quest)
    {
        try
        {
            if (quest.QuestClass != null)
                return quest.QuestClass.Name ?? "(null)";

            return "(no QuestClass)";
        }
        catch
        {
            return "(error)";
        }
    }


    // ============================================================
    // ITEM HANDLING
    // ============================================================

    private static readonly string[][] FillerBundles = new string[][]
    {
        new string[] { "questRewardT2FoodBundle", "questRewardT3FoodBundle", "questRewardT4FoodBundle" },
        new string[] { "questRewardFarmT1Bundle", "questRewardFarmT2Bundle", "questRewardFarmT3Bundle" },
        new string[] { "questRewardAmmoCraftingBundle" },
        new string[] { "questRewardT1MeleeModsBundle", "questRewardT1RangedModsBundle" },
        new string[] { "questRewardT1SkillMagazineBundle", "questRewardT1BookBundle", "questRewardT2BookBundle",
                       "questRewardT3BookBundle", "questRewardT4BookBundle", "questRewardT5BookBundle" }
    };

    private static readonly string[] FillerCategoryNames = new string[] 
        { "Food Filler", "Farming Filler", "Ammo Filler", "Mods Filler", "Skill Books Filler" };

    private static readonly Dictionary<string, string> FillerCategoryAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Food Bundle", "Food Filler" },
            { "Farming Bundle", "Farming Filler" },
            { "Ammo Bundle", "Ammo Filler" },
            { "Mods Bundle", "Mods Filler" },
            { "Skill Books Bundle", "Skill Books Filler" },
        };

    private HashSet<int> receivedItemIndices = new HashSet<int>();
    private string receivedItemSavePath;
    private string recipeProgressionSavePath;

    // Names of individual challenges whose AP location check has already been
    // sent this save, persisted the same way as receivedItemIndices so a
    // reconnect/reload can't resend the same location.
    private HashSet<string> sentChallenges = new HashSet<string>();
    private string challengeSavePath;

    // AP-facing progressive crafting item names, mapped to the ApRecipeGate
    // category they increment. These are progression-only items; they never
    // touch the player's inventory.
    private static readonly Dictionary<string, string> ProgressiveCraftingItemToCategory =
        new Dictionary<string, string>
    {
        { "Progressive Harvesting Tools", "harvesting_tools" },
        { "Progressive Repair Tools", "repair_tools" },
        { "Progressive Salvage Tools", "salvage_tools" },
        { "Progressive Knuckles", "knuckles" },
        { "Progressive Blades", "blades" },
        { "Progressive Clubs", "clubs" },
        { "Progressive Sledgehammers", "sledgehammers" },
        { "Progressive Spears", "spears" },
        { "Progressive Bows", "bows" },
        { "Progressive Backpacks", "backpacks" },
        { "Progressive Handgun Crafting", "handguns" },
        { "Progressive Shotguns", "shotguns" },
        { "Progressive Rifles", "rifles" },
        { "Progressive Machine Guns", "machine_guns" },
        { "Progressive Explosives", "explosives" },
        { "Progressive Robotics", "robotics" },
        { "Progressive Electrician", "electrician" },
        { "Progressive Traps", "traps" },
        { "Progressive Vehicles", "vehicles" },
        { "Progressive Armor Crafting", "armor" },
        { "Progressive Forge Crafting", "forge_crafting" },
        { "Progressive Chicken Coop", "chicken_coop" },
        { "Progressive Dew Collector", "dew_collector" },
        { "Progressive Apiary", "apiary" },
        { "Workbench", "workbench" },
        { "Cement Mixer", "cement_mixer" },
        { "Chemistry Station", "chemistry_station" },
        { "Combining Station", "combining_station" },
        { "Progressive Biome Access", "biome_gear" },
    };

    // AP Trap items with their custom player messages
    private static readonly Dictionary<string, string> TrapItemMessages =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "Dysentery Trap", "You feel a rumbling in your bowels..." },
        { "Sprained Leg Trap", "You feel something give in your leg..." },
        { "Horde Trap", "Something stirs in the distance..." },
        { "Big Mama Trap", "You hear some very large footsteps approaching..." },
        { "Nudity Trap", "You suddenly feel a little less covered..." },
        { "Winded Trap", "You suddenly find yourself completely out of breath..." },
    };

    private static bool IsLevelGateMarkerItem(string itemName)
    {
        return
            itemName == "Level Gate 20" ||
            itemName == "Level Gate 40" ||
            itemName == "Level Gate 60" ||
            itemName == "Level Gate 80";
    }

    private bool GiveItemToPlayer(string itemName)
    {
        // AP progression markers are bookkeeping-only. Returning success lets
        // the normal receipt-index persistence run without any player-facing
        // item or notification.
        if (IsLevelGateMarkerItem(itemName))
            return true;

        bool isRecognizedTrap = TrapItemMessages.ContainsKey(itemName);
        Debug.Log(
            "[AP TRAP DEBUG] GiveItemToPlayer entry; itemName=\"" + itemName +
            "\"; recognizedAsTrap=" + isRecognizedTrap
        );

        // Check for trap items first
        if (isRecognizedTrap)
        {
            Debug.Log(
                "[AP TRAP DEBUG] Calling TriggerTrap; itemName=\"" + itemName + "\""
            );
            return TriggerTrap(itemName);
        }
        Debug.Log(
            "[AP TRAP DEBUG] GiveItemToPlayer called with itemName=\"" + itemName + 
            "\"; isTrapItem=" + TrapItemMessages.ContainsKey(itemName)
        );

        if (ProgressiveCraftingItemToCategory.TryGetValue(itemName, out string recipeCategory))
        {
            ApRecipeGate.IncrementCategoryLevel(recipeCategory);

            if (recipeCategory == "biome_gear")
                RefreshTraderQuestLists();

            return true;
        }

        EntityPlayerLocal player = GameManager.Instance?.World?.GetPrimaryPlayer();
        if (player == null)
        {
            Debug.LogError("[APtest] Could not find local player for item delivery.");
            return false;
        }

        if (itemName == "Talent Point")
        {
            return GrantTalentPoint(player);
        }

        string normalizedCategoryName = itemName;
        if (FillerCategoryAliases.TryGetValue(itemName, out string mappedCategoryName))
            normalizedCategoryName = mappedCategoryName;

        int categoryIndex = -1;
        for (int i = 0; i < FillerCategoryNames.Length; i++)
        {
            if (FillerCategoryNames[i] == normalizedCategoryName)
            {
                categoryIndex = i;
                break;
            }
        }

        if (categoryIndex == -1)
        {
            Debug.LogError("[APtest] Unknown item category: " + itemName);
            return false;
        }

        string[] bundles = FillerBundles[categoryIndex];
        string selectedBundle = bundles[UnityEngine.Random.Range(0, bundles.Length)];

        Debug.Log("[APtest] Resolving filler bundle: " + itemName + " -> " + selectedBundle);

        ItemValue itemValue = ItemClass.GetItem(selectedBundle, true);

        if (itemValue == null || itemValue.IsEmpty())
        {
            Debug.LogError("[APtest] Could not resolve item: " + selectedBundle);
            return false;
        }

        ItemStack itemStack = new ItemStack(itemValue, 1);

        try
        {
            if (player.bag.AddItem(itemStack))
            {
                Debug.Log("[APtest] Delivered filler bundle to bag: " + selectedBundle);
                return true;
            }

            Debug.LogWarning("[APtest] Bag full; dropping filler bundle in world: " + selectedBundle);

            GameManager.Instance.ItemDropServer(
                itemStack,
                player.position,
                Vector3.zero,
                -1,
                60f,
                false
            );

            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError("[APtest] Delivery failed for: " + selectedBundle + ". " + ex.Message);
            return false;
        }
    }

    private bool GrantTalentPoint(EntityPlayerLocal player)
    {
        if (player.Progression == null)
        {
            Debug.LogError("[APtest] Could not grant Talent Point: Progression is null.");
            return false;
        }

        player.Progression.SkillPoints += 1;

        return true;
    }

    private bool TriggerTrap(string trapItemName)
    {
        Debug.Log(
            "[AP TRAP DEBUG] TriggerTrap ENTRY: trapItemName=\"" + trapItemName + "\""
        );

        EntityPlayerLocal player = GameManager.Instance?.World?.GetPrimaryPlayer();
        if (player == null)
        {
            Debug.LogError("[APtest] Could not find local player for trap delivery.");
            return false;
        }

        try
        {
            switch (trapItemName)
            {
                case "Dysentery Trap":
                    return ApplyDysenteryTrap(player);
                case "Sprained Leg Trap":
                    return ApplySpainedLegTrap(player);
                case "Horde Trap":
                    return ApplyHordeTrap(player);
                case "Big Mama Trap":
                    return ApplyBigMamaTrap(player);
                case "Nudity Trap":
                    return ApplyNudityTrap(player);
                case "Winded Trap":
                    return ApplyWindedTrap(player);
                default:
                    Debug.LogError("[APtest] Unknown trap type: " + trapItemName);
                    return false;
            }
        }
        finally
        {
            // Display custom message for the trap
            if (TrapItemMessages.TryGetValue(trapItemName, out string message))
            {
                pendingOutgoingItemTooltip = message;
            }
        }
    }

    private bool ApplyDysenteryTrap(EntityPlayerLocal player)
    {
        if (player.Buffs == null)
        {
            Debug.LogError("[APtest] Player Buffs is null.");
            return false;
        }

        player.Buffs.AddBuff("buffDysenteryCatchFood");
        Debug.Log("[APtest] Dysentery Trap triggered.");
        return true;
    }

    private bool ApplySpainedLegTrap(EntityPlayerLocal player)
    {
        if (player.Buffs == null)
        {
            Debug.LogError("[APtest] Player Buffs is null.");
            return false;
        }

        player.Buffs.AddBuff("buffLegSprained");
        Debug.Log("[APtest] Sprained Leg Trap triggered.");
        return true;
    }

    private bool ApplyHordeTrap(EntityPlayerLocal player)
    {
        // Horde Trap: Execute spawnscouts command twice in succession
        try
        {
            Debug.Log("[APtest] Horde Trap triggered: spawning scouts (attempt 1).");
            ExecuteConsoleCommand("spawnscouts");
            
            Debug.Log("[APtest] Horde Trap triggered: spawning scouts (attempt 2).");
            ExecuteConsoleCommand("spawnscouts");
            
            Debug.Log("[APtest] Horde Trap completed: 2 scout spawns executed.");
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError("[APtest] Failed to trigger Horde Trap: " + ex.Message);
            return false;
        }
    }

    private bool ApplyBigMamaTrap(EntityPlayerLocal player)
    {
        // Big Mama Trap: Execute spawnentity 0 105 command three times in succession
        try
        {
            Debug.Log("[APtest] Big Mama Trap triggered: spawning Big Mama (attempt 1).");
            ExecuteConsoleCommand("spawnentity 0 105");
            
            Debug.Log("[APtest] Big Mama Trap triggered: spawning Big Mama (attempt 2).");
            ExecuteConsoleCommand("spawnentity 0 105");
            
            Debug.Log("[APtest] Big Mama Trap triggered: spawning Big Mama (attempt 3).");
            ExecuteConsoleCommand("spawnentity 0 105");
            
            Debug.Log("[APtest] Big Mama Trap completed: 3 Big Mama spawns executed.");
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError("[APtest] Failed to trigger Big Mama Trap: " + ex.Message);
            return false;
        }
    }

    private bool ApplyNudityTrap(EntityPlayerLocal player)
    {
        try
        {
            if (player.equipment == null)
            {
                Debug.LogError("[APtest] Could not trigger Nudity Trap: player equipment is unavailable.");
                return false;
            }

            player.equipment.SetCosmeticSlot((int)EquipmentSlots.Chest, -1);
            player.equipment.FireEventsForChangedSlots();

            if (player.emodel is EModelSDCS eModel)
                eModel.GenerateMeshes();

            Debug.Log("[APtest] Nudity Trap triggered: chest cosmetic hidden.");
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError("[APtest] Failed to trigger Nudity Trap: " + ex.Message);
            return false;
        }
    }

    private bool ApplyWindedTrap(EntityPlayerLocal player)
    {
        try
        {
            if (player.Stats == null || player.Stats.Stamina == null)
            {
                Debug.LogError("[APtest] Could not trigger Winded Trap: player stamina stat is unavailable.");
                return false;
            }

            player.Stats.Stamina.Value = 0f;
            Debug.Log("[APtest] Winded Trap triggered: player stamina set to 0.");
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError("[APtest] Failed to trigger Winded Trap: " + ex.Message);
            return false;
        }
    }

    private void ExecuteConsoleCommand(string command)
    {
        try
        {
            SdtdConsole console = SingletonMonoBehaviour<SdtdConsole>.Instance;
            if (console == null)
            {
                Debug.LogError("[APtest] SdtdConsole instance not available for command: " + command);
                return;
            }

            List<string> output = console.ExecuteSync(command, null);
            Debug.Log(
                "[APtest] SdtdConsole.ExecuteSync executed command: " + command +
                "; outputLines=" + (output == null ? 0 : output.Count)
            );
        }
        catch (Exception ex)
        {
            Debug.LogError("[APtest] Error executing console command '" + command + "': " + ex.Message);
        }
    }

    private void SpawnScouts(EntityPlayerLocal player)
    {
        // Implemented via ExecuteConsoleCommand - see ApplyHordeTrap
    }

    private void SpawnEntity(EntityPlayerLocal player, int entityTypeId)
    {
        // Implemented via ExecuteConsoleCommand - see ApplyBigMamaTrap
    }

    private void RefreshTraderQuestLists()
    {
        EntityPlayerLocal player = GameManager.Instance?.World?.GetPrimaryPlayer();
        if (player == null)
            return;

        EntityTrader[] traders = UnityEngine.Object.FindObjectsOfType<EntityTrader>();
        foreach (EntityTrader trader in traders)
            trader.ClearActiveQuests(player.entityId);
    }

    // ============================================================
    // BRIDGE COMMUNICATION
    // ============================================================

    public void SendQuestCheck(string tier)
    {
        _ = SendBridgeMessage(
            "GAME_QUEST_COMPLETE:" + tier
        );
    }

    // Sends an AP location check for a non-excluded individual challenge,
    // once per save (persisted via sentChallenges/challengeSavePath).
    public void SendChallengeCheck(string challengeName)
    {
        if (string.IsNullOrWhiteSpace(challengeName))
            return;

        if (sentChallenges.Contains(challengeName))
            return;

        sentChallenges.Add(challengeName);

        try
        {
            if (!string.IsNullOrWhiteSpace(challengeSavePath))
                File.AppendAllText(challengeSavePath, challengeName + "\n");
        }
        catch (Exception ex)
        {
            Debug.LogError("[APtest] Failed to save sent challenge: " + ex.Message);
        }

        _ = SendBridgeMessage(
            "GAME_CHALLENGE_COMPLETE:" + challengeName
        );
    }

    public void SendDeathLink()
    {
        _ = SendBridgeMessage(
            "GAME_DEATH"
        );
    }

    public void SendDeathLink(string playerName)
    {
        _ = SendBridgeMessage(
            "GAME_DEATH:" + playerName
        );
    }

    private async Task SendGameSaveIdIfAvailable()
    {
        if (!connected || stream == null || saveIdSent)
            return;

        string saveName = GamePrefs.GetString(EnumGamePrefs.GameName);

        if (string.IsNullOrWhiteSpace(saveName))
            return;

        saveName = saveName.Trim();

        await SendBridgeMessage(
            "GAME_SAVE_ID:" + saveName
        );

        sentSaveName = saveName;
        saveIdSent = true;
    }

    private async Task SendBridgeMessage(string message)
    {
        if (!connected || stream == null)
            return;

        byte[] data =
            Encoding.UTF8.GetBytes(
                message + "\n"
            );

        try
        {
            await stream.WriteAsync(
                data,
                0,
                data.Length
            );

            await stream.FlushAsync();

            // Keep normal bridge traffic quiet.
            // Only display important messages.
            if (
                message == "GAME_HELLO" ||
                message == "GAME_STATUS:READY" ||
                message.StartsWith("GAME_LEVEL:") ||
                message == "QUEST_COMPLETED"
            )
            {
                Debug.Log(
                    "[APtest] Game -> Client: " +
                    message
                );
            }
        }
        catch (Exception ex)
        {
            Debug.LogError(
                "[APtest] Error sending to client: " +
                ex.Message
            );

            Disconnect();
        }
    }


    private async Task ReceiveMessages()
    {
        byte[] buffer =
            new byte[4096];

        while (
            !shuttingDown &&
            connected &&
            client != null &&
            stream != null
        )
        {
            int count;

            try
            {
                count =
                    await stream.ReadAsync(
                        buffer,
                        0,
                        buffer.Length
                    );
            }
            catch (Exception ex)
            {
                Debug.LogError(
                    "[APtest] Error receiving from client: " +
                    ex.Message
                );

                break;
            }

            if (count <= 0)
            {
                Debug.Log(
                    "[APtest] Local Archipelago client disconnected."
                );

                break;
            }

            string message =
                Encoding.UTF8.GetString(
                    buffer,
                    0,
                    count
                ).Trim();

            if (message.Length == 0)
                continue;

            string[] incomingMessages =
                message.Split(
                    new[] { '\n' },
                    StringSplitOptions.RemoveEmptyEntries
                );

            foreach (string incomingMessage in incomingMessages)
            {
                string singleMessage =
                    incomingMessage.Trim();

                if (singleMessage.Length == 0)
                    continue;

                Debug.Log(
                    "[AP ITEM TRACE] INCOMING message: " + singleMessage
                );

                if (singleMessage == "REQUEST_LEVEL")
                {
                    Debug.Log(
                        "[APtest] Received REQUEST_LEVEL from client."
                    );

                    ReportCurrentLevelForced();
                }
                else if (singleMessage == "TEST_BUFF")
                {
                    Debug.Log(
                        "[APtest] TEST_BUFF received from client!"
                    );

                    EntityPlayerLocal player =
                        GameManager.Instance?.World?.GetPrimaryPlayer();

                    if (player == null)
                    {
                        Debug.LogError(
                            "[APtest] Could not find local player."
                        );

                        return;
                    }

                    player.Buffs.AddBuff(
                        "buffinternalbleeding"
                    );

                }

                else if (singleMessage == "TEST_DEATH")
                {
                    Debug.Log(
                        "[APtest] TEST_DEATH received from client!"
                    );

                    if (APConnectionTest.Instance != null)
                    {
                        APConnectionTest.Instance.SendDeathLink(
                            "7 Days To Die death"
                        );
                    }
                }

                else if (singleMessage == "DEATHLINK")
                {
                    if (!APConnectionTest.Instance.deathLinkEnabled)
                    {
                        Debug.Log(
                            "[APtest] Ignoring DEATHLINK from client: DeathLink is disabled."
                        );

                        continue;
                    }

                    Debug.Log(
                        "[APtest] DEATHLINK received from client!"
                    );

                    APConnectionTest.Instance.deathLinkPending = true;

                    EntityPlayerLocal player =
                        GameManager.Instance?.World?.GetPrimaryPlayer();

                    if (player == null)
                    {
                        Debug.LogError(
                            "[APtest] Could not find local player."
                        );

                        continue;
                    }

                    player.Buffs.AddBuff(
                        "buffinternalbleeding"
                    );
                }
                else if (singleMessage.StartsWith("AP_SESSION_ID:"))
                {
                    string sessionIdentifier =
                        singleMessage.Substring("AP_SESSION_ID:".Length).Trim();

                    InitializeReceivedItemHistory(sessionIdentifier);
                    tooltipTestPending = true;
                    tooltipPendingObservedLogged = false;

                    Debug.Log(
                        "[AP TOOLTIP TEST] AP_SESSION_ID received; tooltip test armed."
                    );
                }
                else if (singleMessage.StartsWith("ITEM:"))
                {
                    if (!receivedItemHistoryInitialized)
                    {
                        InitializeReceivedItemHistory(apSessionIdentifier);

                        if (!receivedItemHistoryInitialized)
                        {
                            Debug.LogWarning(
                                "[APtest] Deferring AP item until save-scoped history is initialized."
                            );

                            continue;
                        }
                    }

                    string payload = singleMessage.Substring(5).Trim();
                    int separator = payload.IndexOf('|');

                    int itemIndex = -1;
                    string itemName = payload;

                    if (separator >= 0)
                    {
                        string indexText = payload.Substring(0, separator).Trim();
                        if (int.TryParse(indexText, out int parsedIndex))
                        {
                            itemIndex = parsedIndex;
                            itemName = payload.Substring(separator + 1).Trim();
                        }
                    }

                    if (itemIndex >= 0 && receivedItemIndices.Contains(itemIndex))
                    {
                        Debug.Log(
                            "[AP ITEM TRACE] Duplicate check: rejected for item " +
                            itemName + " (index " + itemIndex + ")."
                        );

                        Debug.Log("[APtest] Duplicate AP item index already delivered: " + itemIndex);
                        continue;
                    }

                    Debug.Log(
                        "[AP ITEM TRACE] Parsed item: " + itemName +
                        " (index " + itemIndex + ")."
                    );

                    Debug.Log(
                        "[AP ITEM TRACE] Duplicate check: accepted."
                    );

                    Debug.Log("[APtest] ITEM received: " + itemName + " (index " + itemIndex + ")");

                    Debug.Log(
                        "[AP ITEM TRACE] GiveItemToPlayer(" + itemName + ") called."
                    );

                    // TRAP DEBUG: Check if this is recognized as a trap item
                    bool isRecognizedTrap = TrapItemMessages.ContainsKey(itemName);
                    Debug.Log(
                        "[AP TRAP DEBUG] About to dispatch item; itemName=\"" + itemName +
                        "\"; deliveryIndex=" + itemIndex +
                        "; recognizedAsTrap=" + isRecognizedTrap +
                        "; trapItemsDictSize=" + TrapItemMessages.Count
                    );

                    bool delivered = GiveItemToPlayer(itemName);

                    Debug.Log(
                        "[AP ITEM TRACE] GiveItemToPlayer(" + itemName + ") returned: " +
                        delivered
                    );

                    Debug.Log("[APtest] ITEM delivery result: " + itemName + " => " + delivered);

                    if (delivered && itemIndex >= 0)
                    {
                        SaveReceivedItemIndex(itemIndex);

                        Debug.Log(
                            "[AP ITEM TRACE] AP bookkeeping updated for item index: " +
                            itemIndex
                        );
                    }
                }
                else if (singleMessage.StartsWith("GAME_TOOLTIP:"))
                {
                    pendingGameTooltip =
                        singleMessage.Substring("GAME_TOOLTIP:".Length);
                }
                else if (singleMessage.StartsWith("OUTGOING_CHECK_TOOLTIP:"))
                {
                    pendingOutgoingItemTooltip =
                        singleMessage.Substring("OUTGOING_CHECK_TOOLTIP:".Length);
                }
                else if (singleMessage == "QUEST_APPROVED")
                {
                    // Quest approval handling can go here later.
                }
                else if (singleMessage.StartsWith("CONFIG_LEVEL_CHECKS:"))
                {
                    string valueText = singleMessage.Substring("CONFIG_LEVEL_CHECKS:".Length).Trim();

                    if (int.TryParse(valueText, out int levelChecks))
                    {
                        APConnectionTest.Instance.configuredLevelChecks = levelChecks;
                    }
                    else
                    {
                        Debug.LogWarning("[APtest] Invalid CONFIG_LEVEL_CHECKS value: " + valueText);
                    }
                }
                else if (singleMessage.StartsWith("CONFIG_DEATH_LINK:"))
                {
                    // Only sets the initial state for this connection; /deathlink
                    // still overrides it for the remainder of the session.
                    if (!APConnectionTest.Instance.deathLinkConfigured)
                    {
                        string valueText = singleMessage.Substring("CONFIG_DEATH_LINK:".Length).Trim();

                        bool deathLinkOption =
                            valueText == "1" ||
                            valueText.Equals("true", StringComparison.OrdinalIgnoreCase);

                        APConnectionTest.Instance.deathLinkEnabled = deathLinkOption;
                        APConnectionTest.Instance.deathLinkConfigured = true;
                    }
                }
                else if (singleMessage.StartsWith("SET_DEATH_LINK:"))
                {
                    // Sent by the Archipelago client's /deathlink command; always
                    // applies (unlike CONFIG_DEATH_LINK) since it's an explicit
                    // runtime override for the current session.
                    string valueText = singleMessage.Substring("SET_DEATH_LINK:".Length).Trim();

                    bool deathLinkOption =
                        valueText == "1" ||
                        valueText.Equals("true", StringComparison.OrdinalIgnoreCase);

                    APConnectionTest.Instance.deathLinkEnabled = deathLinkOption;
                    APConnectionTest.Instance.deathLinkConfigured = true;
                }
                else
                {
                }
            }
        }
    }
    private void Disconnect()
    {
        if (
            !connected &&
            client == null &&
            stream == null
        )
        {
            return;
        }

        Debug.Log(
            "[APtest] Closing local Archipelago connection."
        );

        connected = false;

        try
        {
            if (stream != null)
            {
                stream.Dispose();
            }

            if (client != null)
            {
                client.Close();
            }
        }
        catch (Exception ex)
        {
            Debug.LogError(
                "[APtest] Error closing Archipelago connection: " + ex.Message
            );
        }

        stream = null;
        client = null;
        saveIdSent = false;
    }

    private void OnDestroy()
    {
        Debug.Log(
            "[APtest] Shutting down local bridge."
        );

        shuttingDown = true;

        Disconnect();
    }
}

[HarmonyPatch(typeof(XUiC_PopupToolTip), "DisplayTooltipText")]
public static class ArchipelagoTooltipDisplayDiagnosticPatch
{
    private static XUiC_PopupToolTip pendingDrawCallComparison;
    private static int pendingDrawCallComparisonFrame = -1;

    private static string GetQueuedTooltipText(XUiC_PopupToolTip popupToolTip)
    {
        if (popupToolTip.tooltipQueue.Count == 0)
            return "<none>";

        object queuedTooltip = popupToolTip.tooltipQueue.Peek();
        FieldInfo textField = queuedTooltip.GetType().GetField(
            "Text",
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic
        );

        return textField?.GetValue(queuedTooltip) as string ?? "<unavailable>";
    }

    private static void Prefix(XUiC_PopupToolTip __instance)
    {
    }

    private static void Postfix(XUiC_PopupToolTip __instance)
    {
        if (!APConnectionTest.TooltipDisplayDiagnosticArmed)
            return;

        RebuildTooltipPanelDrawCalls(__instance);
        pendingDrawCallComparison = __instance;
        pendingDrawCallComparisonFrame = Time.frameCount;
    }

    public static void ProcessPendingDrawCallComparison()
    {
        if (pendingDrawCallComparison == null ||
            Time.frameCount <= pendingDrawCallComparisonFrame)
        {
            return;
        }

        LogTooltipDrawCallComparison(pendingDrawCallComparison);
        pendingDrawCallComparison = null;
        pendingDrawCallComparisonFrame = -1;
        APConnectionTest.TooltipDisplayDiagnosticArmed = false;
    }

    private static void LogTooltipDrawCallComparison(XUiC_PopupToolTip popupToolTip)
    {
        Component tooltipPanel = FindTooltipPanel(popupToolTip);
        LogFirstDrawCall(tooltipPanel, "Tooltip");

        Transform root = popupToolTip?.xui?.transform;
        Component vanillaLabel = null;

        if (root != null)
        {
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child.name != "lblVersion" || !child.gameObject.activeInHierarchy)
                    continue;

                vanillaLabel = FindComponentByTypeName(child.gameObject, "UILabel");
                if (vanillaLabel != null)
                    break;
            }
        }

        Component vanillaPanel = GetReflectedComponent(vanillaLabel, "panel");
        LogFirstDrawCall(vanillaPanel, "Vanilla lblVersion");
    }

    private static Component FindTooltipPanel(XUiC_PopupToolTip popupToolTip)
    {
        Transform viewTransform = GetViewTransform(popupToolTip?.ViewComponent);

        if (viewTransform == null)
            return null;

        return FindComponentInChildrenByTypeName(viewTransform, "UIPanel");
    }

    public static Transform GetViewTransform(XUiView view)
    {
        Type type = view?.GetType();

        while (type != null)
        {
            FieldInfo field = type.GetField(
                "uiTransform",
                BindingFlags.Instance |
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.DeclaredOnly
            );

            if (field != null)
                return field.GetValue(view) as Transform;

            type = type.BaseType;
        }

        return null;
    }

    public static Component FindComponentInChildrenByTypeName(
        Transform root,
        string typeName
    )
    {
        foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
        {
            Component component = FindComponentByTypeName(child.gameObject, typeName);

            if (component != null)
                return component;
        }

        return null;
    }

    public static Component FindComponentByTypeName(
        GameObject gameObject,
        string typeName
    )
    {
        foreach (Component component in gameObject.GetComponents<Component>())
        {
            if (component != null && component.GetType().Name == typeName)
                return component;
        }

        return null;
    }

    private static Component GetReflectedComponent(object instance, string memberName)
    {
        object value = GetReflectedMember(instance, memberName);
        return value as Component;
    }

    private static void LogFirstDrawCall(Component panel, string label)
    {
        if (panel == null)
        {
            Debug.Log("[AP TOOLTIP TEST] " + label + " draw call: panel=null");
            return;
        }

        object drawCalls = GetReflectedMember(panel, "drawCalls");
        object drawCall = GetFirstEnumerableValue(drawCalls);

        if (drawCall == null)
        {
            Debug.Log(
                "[AP TOOLTIP TEST] " + label +
                " draw call: panel=" + panel + ", drawCalls=0"
            );

            return;
        }

        Component drawCallComponent = drawCall as Component;
        MeshRenderer renderer = drawCallComponent == null
            ? null
            : drawCallComponent.GetComponent<MeshRenderer>();
        MeshFilter filter = drawCallComponent == null
            ? null
            : drawCallComponent.GetComponent<MeshFilter>();
        Material sharedMaterial = renderer == null ? null : renderer.sharedMaterial;
        object panelFromDrawCall = GetReflectedMember(drawCall, "panel");
        Bounds bounds = renderer == null ? new Bounds() : renderer.bounds;
        int vertexCount = filter == null || filter.sharedMesh == null
            ? -1
            : filter.sharedMesh.vertexCount;
        int indexCount = filter == null || filter.sharedMesh == null
            ? -1
            : filter.sharedMesh.triangles.Length;

        Debug.Log(
            "[AP TOOLTIP TEST] " + label + " draw call: " +
            "renderQueue=" + GetReflectedMember(drawCall, "renderQueue") +
            ", mRenderQueue=" + GetReflectedMember(drawCall, "mRenderQueue") +
            ", depthStart=" + GetReflectedMember(drawCall, "depthStart") +
            ", depthEnd=" + GetReflectedMember(drawCall, "depthEnd") +
            ", enabled=" + GetReflectedMember(drawCall, "enabled") +
            ", rendererEnabled=" + (renderer != null && renderer.enabled) +
            ", rendererVisible=" + (renderer != null && renderer.isVisible) +
            ", bounds=" + bounds +
            ", sharedMaterial=" + sharedMaterial +
            ", shader=" + (sharedMaterial == null ? "null" : sharedMaterial.shader.name) +
            ", materialRenderQueue=" + (sharedMaterial == null ? -1 : sharedMaterial.renderQueue) +
            ", materialInstanceId=" + (sharedMaterial == null ? -1 : sharedMaterial.GetInstanceID()) +
            ", mainTexture=" + GetReflectedMember(drawCall, "mainTexture") +
            ", vertexCount=" + vertexCount +
            ", indexCount=" + indexCount +
            ", panel=" + panelFromDrawCall +
            ", panelEnabled=" + GetReflectedMember(panel, "enabled") +
            ", panelAlpha=" + GetReflectedMember(panel, "alpha") +
            ", panelDepth=" + GetReflectedMember(panel, "depth") +
            ", panelClipping=" + GetReflectedMember(panel, "clipping") +
            ", panelClipRange=" + GetReflectedMember(panel, "clipRange") +
            ", drawCallPosition=" +
            (drawCallComponent == null ? "null" : drawCallComponent.transform.position) +
            ", drawCallLossyScale=" +
            (drawCallComponent == null ? "null" : drawCallComponent.transform.lossyScale) +
            ", panelRegistered=" + IsMemberInStaticList(panel, "list") +
            ", drawCallRegistered=" + IsMemberInStaticList(drawCall, "activeList")
        );
    }

    public static object GetReflectedMember(object instance, string memberName)
    {
        if (instance == null)
            return null;

        Type type = instance.GetType();

        while (type != null)
        {
            FieldInfo field = type.GetField(
                memberName,
                BindingFlags.Instance |
                BindingFlags.Static |
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.DeclaredOnly
            );

            if (field != null)
                return field.GetValue(field.IsStatic ? null : instance);

            PropertyInfo property = type.GetProperty(
                memberName,
                BindingFlags.Instance |
                BindingFlags.Static |
                BindingFlags.Public |
                BindingFlags.NonPublic
            );

            if (property != null && property.GetIndexParameters().Length == 0)
                return property.GetValue(property.GetMethod.IsStatic ? null : instance, null);

            type = type.BaseType;
        }

        return null;
    }

    private static object GetFirstEnumerableValue(object value)
    {
        if (!(value is IEnumerable enumerable))
            return null;

        foreach (object item in enumerable)
            return item;

        return null;
    }

    private static bool IsMemberInStaticList(object instance, string memberName)
    {
        if (instance == null)
            return false;

        object list = GetReflectedMember(instance.GetType(), memberName);
        if (!(list is IEnumerable enumerable))
            return false;

        foreach (object item in enumerable)
        {
            if (ReferenceEquals(item, instance))
                return true;
        }

        return false;
    }

    private static void RebuildTooltipPanelDrawCalls(XUiC_PopupToolTip popupToolTip)
    {
        if (popupToolTip?.ViewComponent == null)
            return;

        Transform viewTransform = null;
        Type viewType = popupToolTip.ViewComponent.GetType();

        while (viewType != null && viewTransform == null)
        {
            FieldInfo transformField = viewType.GetField(
                "uiTransform",
                BindingFlags.Instance |
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.DeclaredOnly
            );

            if (transformField != null)
                viewTransform = transformField.GetValue(popupToolTip.ViewComponent) as Transform;

            viewType = viewType.BaseType;
        }

        if (viewTransform == null)
            return;

        foreach (Transform child in viewTransform.GetComponentsInChildren<Transform>(true))
        {
            foreach (Component component in child.GetComponents<Component>())
            {
                if (component == null || component.GetType().Name != "UIPanel")
                    continue;

                MethodInfo rebuildMethod = component.GetType().GetMethod(
                    "RebuildAllDrawCalls",
                    BindingFlags.Instance |
                    BindingFlags.Public |
                    BindingFlags.NonPublic
                );

                FieldInfo renderQueueField = FindField(component.GetType(), "renderQueue");
                FieldInfo startingQueueField = FindField(component.GetType(), "startingRenderQueue");

                if (renderQueueField != null && startingQueueField != null)
                {
                    renderQueueField.SetValue(
                        component,
                        Enum.Parse(renderQueueField.FieldType, "Explicit")
                    );
                    startingQueueField.SetValue(component, 3000);
                }

                rebuildMethod?.Invoke(component, null);
                return;
            }
        }
    }

    private static FieldInfo FindField(Type type, string fieldName)
    {
        while (type != null)
        {
            FieldInfo field = type.GetField(
                fieldName,
                BindingFlags.Instance |
                BindingFlags.Static |
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.DeclaredOnly
            );

            if (field != null)
                return field;

            type = type.BaseType;
        }

        return null;
    }
}

[HarmonyPatch(typeof(QuestJournal), "CompleteQuest")]
public class QuestCompletePatch
{
    public static void Prefix(Quest q)
    {
        if (q == null)
        {
            return;
        }

        if (string.Equals(q.ID, "intro_buried_supplies", StringComparison.OrdinalIgnoreCase))
        {
            if (APConnectionTest.Instance != null)
                APConnectionTest.Instance.SendQuestCheck("tier1");

            return;
        }

        if (q.AddsProgression)
        {
            string questID = q.ID;

            for (int i = 1; i <= 6; i++)
            {
                if (questID.Contains("tier" + i))
                {
                    if (APConnectionTest.Instance != null)
                    {
                        APConnectionTest.Instance.SendQuestCheck(
                            "tier" + i
                        );
                    }
                    else
                    {
                        Debug.Log(
                            "[APtest] ERROR: APConnectionTest.Instance is null"
                        );
                    }

                    break;
                }
            }
        }
    }
}

// Postfix so the vanilla per-challenge reward (Challenge.Redeem fires
// ChallengeClass.RewardEvent via GameEventManager) always runs first/
// unaffected; this only ever adds an AP location check for the individual
// challenge that was just redeemed.
[HarmonyPatch(typeof(Challenge), "Redeem")]
public class ChallengeRedeemPatch
{
    // Biome survival groups are excluded by their exact RewardEvent (data-
    // matched, not by name), since they control Progressive Biome Access
    // instead of granting an AP location. groupCompleteChallenge is excluded
    // by name: it is a self-referential "redeem the whole group" meta-entry,
    // not a real individual objective.
    private static readonly HashSet<string> ExcludedGroupRewardEvents = new HashSet<string>
    {
        "challenge_group_reward_burnt",
        "challenge_group_reward_desert",
        "challenge_group_reward_snow",
        "challenge_group_reward_wasteland",
    };

    // ChallengeClass.NewClass lowercases the name at parse time
    // (new ChallengeClass(id.ToLower())), so this must compare case-
    // insensitively against the runtime (lowercase) ChallengeClass.Name.
    private static readonly HashSet<string> ExcludedChallengeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "groupCompleteChallenge",
    };

    public static void Postfix(Challenge __instance)
    {
        if (__instance == null || __instance.ChallengeClass == null || APConnectionTest.Instance == null)
            return;

        string challengeName = __instance.ChallengeClass.Name;

        if (string.IsNullOrWhiteSpace(challengeName) || ExcludedChallengeNames.Contains(challengeName))
            return;

        ChallengeGroup group = __instance.ChallengeGroup;

        if (group != null && group.RewardEvent != null && ExcludedGroupRewardEvents.Contains(group.RewardEvent))
            return;

        APConnectionTest.Instance.SendChallengeCheck(challengeName);
    }
}

[HarmonyPatch]
[HarmonyPatch(typeof(EntityPlayerLocal), "OnDeathUpdate")]
public class PlayerDeathPatch
{
    public static void Prefix(EntityPlayerLocal __instance)
    {
        if (APConnectionTest.Instance == null)
            return;


        if (APConnectionTest.Instance.deathLinkPending)
        {
            Debug.Log(
                "[APtest] Ignoring DeathLink-caused death."
            );

            // OnDeathUpdate fires every tick while dead, so this must also
            // mark the death as reported to stop the next tick from falling
            // through and sending a spurious duplicate DeathLink.
            APConnectionTest.Instance.deathLinkPending = false;
            APConnectionTest.Instance.deathReported = true;
            APConnectionTest.Instance.waitingForRespawn = true;

            return;
        }


        if (APConnectionTest.Instance.deathReported)
            return;


        APConnectionTest.Instance.deathReported = true;
        APConnectionTest.Instance.waitingForRespawn = true;

        if (!APConnectionTest.Instance.deathLinkEnabled)
        {
            Debug.Log(
                "[APtest] Player death detected. DeathLink is disabled; not sending."
            );

            return;
        }

        Debug.Log(
            "[APtest] Player death detected. Sending DeathLink."
        );


        APConnectionTest.Instance.SendDeathLink(
            __instance.EntityName
        );
    }
}

[HarmonyPatch(typeof(Progression), "AddLevelExp")]
public class SuppressVanillaSkillPointPatch
{
    // AddLevelExp runs for every XP gain, not just ones that cross a level
    // threshold, so we compare Level before/after to catch an actual level-up.
    public static void Prefix(Progression __instance, out int __state)
    {
        __state = __instance.Level;
    }

    public static void Postfix(Progression __instance, int __state)
    {
        int levelsGained = __instance.Level - __state;

        if (levelsGained <= 0)
            return;

        int configuredLevelChecks =
            APConnectionTest.Instance != null
                ? APConnectionTest.Instance.configuredLevelChecks
                : 100;

        // Only suppress the vanilla point for levels within the configured
        // AP range; a single call can span multiple levels, so count how
        // many of the newly reached levels actually fall in that range.
        int suppressedLevels = 0;
        for (int level = __state + 1; level <= __instance.Level; level++)
        {
            if (level <= configuredLevelChecks)
                suppressedLevels++;
        }

        if (suppressedLevels <= 0)
            return;

        int pointsToRevoke = suppressedLevels * Progression.SkillPointsPerLevel;

        if (pointsToRevoke <= 0)
            return;

        __instance.SkillPoints = Math.Max(0, __instance.SkillPoints - pointsToRevoke);

        Debug.Log(
            "[APtest] Suppressed " + pointsToRevoke +
            " vanilla skill point(s) from level-up (level " +
            __state + " -> " + __instance.Level +
            ", configured level_checks: " + configuredLevelChecks + ")."
        );
    }
}

// ============================================================
// AP RECIPE GATING
// ============================================================
//
// Central authoritative choke points:
//   - Recipe.IsUnlocked(EntityPlayer) is read by both the crafting UI
//     (ItemActionEntryCraft) and quest/challenge requirement checks
//     (RecipeUnlocked), so patching it suppresses crafting and greys out
//     the recipe in the UI with a single hook.
//   - XUiC_CraftingQueue.AddRecipeToCraftAtIndex is the point every crafting
//     entry path (AddItemToQueue overloads, AddRecipeToCraft) funnels
//     through before a recipe is written into a craft stack, and it does
//     not call Recipe.IsUnlocked itself, so it needs its own guard.
//   - Recipe.GetCraftingTier(EntityPlayer) determines the max craftable
//     quality; armor unlock is all-or-nothing per weight class, but quality
//     is what "Progressive Armor Crafting" actually needs to gate.
//
// Every non-baseline recipe tier below is fully AP-controlled: crafting is
// allowed only once the matching category's progression level (persisted
// per AP session/save, like receivedItemIndices) is high enough, regardless
// of vanilla in-game skill level. Baseline/Stone-Pipe tier recipes are never
// registered here, so vanilla behavior for them is untouched.
public static class ApRecipeGate
{
    public const int ArmorMaxQuality = 5;

    private static readonly Dictionary<string, (string category, int tier)> RecipeTierMap =
        new Dictionary<string, (string category, int tier)>();

    public static readonly Dictionary<string, int> CategoryLevels = new Dictionary<string, int>
    {
        { "harvesting_tools", 0 },
        { "repair_tools", 0 },
        { "salvage_tools", 0 },
        { "knuckles", 0 },
        { "blades", 0 },
        { "clubs", 0 },
        { "sledgehammers", 0 },
        { "spears", 0 },
        { "bows", 0 },
        { "backpacks", 0 },
        { "handguns", 0 },
        { "shotguns", 0 },
        { "rifles", 0 },
        { "machine_guns", 0 },
        { "explosives", 0 },
        { "robotics", 0 },
        { "electrician", 0 },
        { "traps", 0 },
        { "vehicles", 0 },
        { "armor", 0 },
        { "forge_crafting", 0 },
        { "chicken_coop", 0 },
        { "dew_collector", 0 },
        { "apiary", 0 },
        { "workbench", 0 },
        { "cement_mixer", 0 },
        { "chemistry_station", 0 },
        { "combining_station", 0 },
        { "biome_gear", 0 },
    };

    private static string statePath;

    static ApRecipeGate()
    {
        RegisterTier("harvesting_tools", 1, "meleeToolPickT1IronPickaxe", "meleeToolShovelT1IronShovel", "meleeToolAxeT1IronFireaxe");
        RegisterTier("harvesting_tools", 2, "meleeToolPickT2SteelPickaxe", "meleeToolShovelT2SteelShovel", "meleeToolAxeT2SteelAxe");
        RegisterTier("harvesting_tools", 3, "meleeToolPickT3Auger", "meleeToolAxeT3Chainsaw");

        RegisterTier("repair_tools", 1, "meleeToolRepairT1ClawHammer");
        RegisterTier("repair_tools", 2, "meleeToolRepairT3Nailgun");

        RegisterTier("salvage_tools", 1, "meleeToolSalvageT1Wrench");
        RegisterTier("salvage_tools", 2, "meleeToolSalvageT2Ratchet");
        RegisterTier("salvage_tools", 3, "meleeToolSalvageT3ImpactDriver");

        RegisterTier("knuckles", 1, "meleeWpnKnucklesT1IronKnuckles");
        RegisterTier("knuckles", 2, "meleeWpnKnucklesT3SteelKnuckles");

        RegisterTier("blades", 1, "meleeWpnBladeT1HuntingKnife");
        RegisterTier("blades", 2, "meleeWpnBladeT3Machete");

        RegisterTier("clubs", 1, "meleeWpnClubT1BaseballBat");
        RegisterTier("clubs", 2, "meleeWpnClubT3SteelClub");

        RegisterTier("sledgehammers", 1, "meleeWpnSledgeT1IronSledgehammer");
        RegisterTier("sledgehammers", 2, "meleeWpnSledgeT3SteelSledgehammer");

        RegisterTier("spears", 1, "meleeWpnSpearT1IronSpear");
        RegisterTier("spears", 2, "meleeWpnSpearT3SteelSpear");

        RegisterTier("backpacks", 1, "backpackSmall");
        RegisterTier("backpacks", 2, "backpackMedium");
        RegisterTier("backpacks", 3, "backpackLarge");

        // Verified game unlock order (not the internal T-number): Wooden Bow,
        // then Iron Crossbow, then Compound Bow, then Compound Crossbow.
        RegisterTier("bows", 1, "gunBowT1WoodenBow");
        RegisterTier("bows", 2, "gunBowT1IronCrossbow");
        RegisterTier("bows", 3, "gunBowT3CompoundBow");
        RegisterTier("bows", 4, "gunBowT3CompoundCrossbow");

        RegisterTier("handguns", 1, "gunHandgunT1Pistol");
        RegisterTier("handguns", 2, "gunHandgunT2Magnum44");
        RegisterTier("handguns", 3, "gunHandgunT3SMG5");
        RegisterTier("handguns", 4, "gunHandgunT3DesertVulture");

        RegisterTier("shotguns", 1, "gunShotgunT1DoubleBarrel");
        RegisterTier("shotguns", 2, "gunShotgunT2PumpShotgun");
        RegisterTier("shotguns", 3, "gunShotgunT3AutoShotgun");

        RegisterTier("rifles", 1, "gunRifleT1HuntingRifle");
        RegisterTier("rifles", 2, "gunRifleT2LeverActionRifle");
        RegisterTier("rifles", 3, "gunRifleT3SniperRifle");

        RegisterTier("machine_guns", 1, "gunMGT1AK47");
        RegisterTier("machine_guns", 2, "gunMGT2TacticalAR");
        RegisterTier("machine_guns", 3, "gunMGT3M60");

        // Progressive explosives uses the same multi-recipe-per-tier pattern as
        // the workstation progression: each AP level unlocks the full tier and
        // everything below it, while keeping all vanilla unlock state behind the
        // AP gate.
        RegisterTier("explosives", 1, "thrownAmmoPipeBomb", "thrownGrenade", "mineCookingPot");
        RegisterTier("explosives", 2, "thrownDynamite", "thrownGrenadeContact", "mineHubcap");
        RegisterTier("explosives", 3, "mineAirFilter", "resourceGunPowder", "thrownTimedCharge");
        RegisterTier("explosives", 4, "resourceRocketTip", "resourceRocketCasing", "ammoRocketFrag", "ammoRocketHE");
        RegisterTier("explosives", 5, "gunExplosivesT3RocketLauncher");

        // Robotics is two interleaved lines (baton upgrade + bot line)
        // sharing one AP category; each stage is still a distinct recipe.
        RegisterTier("robotics", 1, "gunBotT1JunkSledge");
        RegisterTier("robotics", 2, "meleeWpnBatonT2StunBaton");
        RegisterTier("robotics", 3, "gunBotT2JunkTurret");
        RegisterTier("robotics", 4, "gunBotT3JunkDrone");

        // Progressive electrician follows the same all-recipes-per-tier model as
        // the validated in-game progression: early power generation and relay
        // items unlock in tier 1, motion sensor / timer relay in tier 2, and the
        // battery bank / powered gate entries in tier 3, then car battery in tier 4.
        RegisterTier("electrician", 1, "generatorbank", "electricwirerelay", "switch", "tripwirepost",
          "ceilingLight01_player", "industrialLight01_player", "industrialLight02_player", "ceilingLight07_player");
        RegisterTier("electrician", 2, "motionsensor", "electrictimerrelay",
          "pressureplate", "pressureplateLong", "spotlightPlayer", "speaker");
        RegisterTier("electrician", 3, "batterybank",
          "vaultDoor01_Powered", "vaultDoor01Double_Powered", "vaultHatch01_Powered",
          "ironGarageDoor_PoweredBlockVariantHelper",
          "woodenGarageDoor3x3_PoweredBlockVariantHelper", "woodenGarageDoor4x3_PoweredBlockVariantHelper",
          "woodenGarageDoor5x3_PoweredBlockVariantHelper",
          "steelGarageDoor3x3_PoweredBlockVariantHelper", "steelGarageDoor4x3_PoweredBlockVariantHelper",
          "steelGarageDoor5x3_PoweredBlockVariantHelper", "metalReinforcedWoodDrawBridgePowered");
        RegisterTier("electrician", 4, "carBattery");

        // Progressive trap unlocks use the same recipe-per-tier gate pattern as
        // the vanilla progression track: early fence/razor traps, then shotgun turret,
        // then auto turret, then the endgame m60 turret.
        RegisterTier("traps", 1, "electricfencepost", "bladeTrap", "dartTrap");
        RegisterTier("traps", 2, "shotgunTurret");
        RegisterTier("traps", 3, "autoTurret");
        RegisterTier("traps", 4, "m60Turret");

        // Progressive vehicles follow the actual progression unlock order from
        // progression.xml: bicycle -> minibike -> motorcycle -> truck -> gyrocopter,
        // including all craft components and fuel resources per tier.
        RegisterTier("vehicles", 1, "vehicleBicycleChassis", "vehicleBicycleHandlebars", "vehicleWheels");
        RegisterTier("vehicles", 2, "vehicleMinibikeChassis", "vehicleMinibikeHandlebars", "resourceOil", "ammoGasCan");
        RegisterTier("vehicles", 3, "vehicleMotorcycleChassis", "vehicleMotorcycleHandlebars", "ammoGasCanBundle");
        RegisterTier("vehicles", 4, "vehicleTruck4x4Chassis", "vehicleTruck4x4Accessories");
        RegisterTier("vehicles", 5, "vehicleGyroCopterChassis", "vehicleGyroCopterAccessories");

        // Workstation upgrade parts (Advanced Bellows/Anvil/Crucible, Brooding
        // Lamp/Chicken Run/Nesting Box, Gatherer/Tarp/Water Filter) are plain
        // Recipe entries gated in vanilla by the "craftingWorkstations" XP skill
        // (progression.xml RecipeTagUnlocked, tag == recipe name), not by a
        // spendable perk or item mod slot mechanic, so they use the same
        // RegisterTier gate as every other category here.
        RegisterTier("forge_crafting", 1, "forge");
        RegisterTier("forge_crafting", 2, "toolBellows");
        RegisterTier("forge_crafting", 3, "toolAnvil");
        RegisterTier("forge_crafting", 4, "toolForgeCrucible");

        RegisterTier("chicken_coop", 1, "cntChickenCoop");
        RegisterTier("chicken_coop", 2, "toolChickenCoopLamp");
        RegisterTier("chicken_coop", 3, "toolChickenCoopRun");
        RegisterTier("chicken_coop", 4, "toolChickenCoopNestingBox");

        RegisterTier("dew_collector", 1, "cntDewCollector");
        RegisterTier("dew_collector", 2, "toolDewGatherer");
        RegisterTier("dew_collector", 3, "toolDewTarp");
        RegisterTier("dew_collector", 4, "toolDewFilter");

        RegisterTier("apiary", 1, "cntApiary");
        RegisterTier("apiary", 2, "toolApiaryBroodBox");
        RegisterTier("apiary", 3, "toolApiaryExtractor");
        RegisterTier("apiary", 4, "toolApiarySmoker");

        // Workbench unlocks the block and the Lockpick recipe together at level 1.
        RegisterTier("workbench", 1, "workbench", "resourceLockPick");

        // combineStation carries no "learnable" tag in vanilla (always
        // unlocked), so the AP gate is the only thing restricting it.
        RegisterTier("cement_mixer", 1, "cementMixer");
        RegisterTier("chemistry_station", 1, "chemistryStation");
        RegisterTier("combining_station", 1, "combineStation");

        // biomeWeatherItem1-4: armor gear granted by completing the Burnt
        // Forest/Desert/Snow/Wasteland biome challenge groups, which set a
        // CVar that Recipe.IsUnlocked reads directly (no RecipeTagUnlocked
        // entry exists for these tags) - still funnels through the same
        // Recipe.IsUnlocked gate, so no new hook is needed.
        RegisterTier("biome_gear", 1, "biomeWeatherItem1");
        RegisterTier("biome_gear", 2, "biomeWeatherItem2");
        RegisterTier("biome_gear", 3, "biomeWeatherItem3");
        RegisterTier("biome_gear", 4, "biomeWeatherItem4");
    }

    private static void RegisterTier(string category, int tier, params string[] recipeNames)
    {
        foreach (string recipeName in recipeNames)
            RecipeTierMap[recipeName] = (category, tier);
    }

    // Non-primitive armor recipes (all Light/Medium/Heavy sets) share one
    // unlock gate instead of the per-tier RecipeTierMap used above.
    public static bool IsArmorRecipe(string recipeName, out bool isPrimitive)
    {
        isPrimitive = recipeName.StartsWith("armorPrimitive", StringComparison.Ordinal);
        return recipeName.StartsWith("armor", StringComparison.Ordinal);
    }

    public static int GetCategoryLevel(string category)
    {
        return CategoryLevels.TryGetValue(category, out int level) ? level : 0;
    }

    // Non-AP-controlled recipes fall through to vanillaResult, so their
    // behavior is completely untouched.
    public static bool IsRecipeAllowed(string recipeName, bool vanillaResult)
    {
        if (RecipeTierMap.TryGetValue(recipeName, out var requirement))
            return GetCategoryLevel(requirement.category) >= requirement.tier;

        if (IsArmorRecipe(recipeName, out bool isPrimitive) && !isPrimitive)
            return GetCategoryLevel("armor") >= 1;

        return vanillaResult;
    }

    public static int GetArmorQualityCap(string recipeName, int vanillaResult)
    {
        if (!IsArmorRecipe(recipeName, out bool isPrimitive) || isPrimitive)
            return vanillaResult;

        // Vanilla's minimum craftable quality is 1, not 0; armor_level 0 is
        // still fully locked via IsRecipeAllowed, so clamping the floor here
        // only prevents an unreachable quality-0 value, never a bypass.
        return Math.Min(Math.Max(GetCategoryLevel("armor"), 1), ArmorMaxQuality);
    }

    // Recipe.GetCraftingTier is a second, independent vanilla gate (the
    // per-level "CraftingTier" passive effect) checked by
    // ItemActionEntryCraft.RefreshEnabled (craftingTier > GetCraftingTier(...))
    // in addition to Recipe.IsUnlocked. Weapon/tool recipes have real
    // CraftingTier entries in progression.xml keyed by vanilla character
    // level, so an AP-unlocked-but-underleveled recipe could still show as
    // locked even though IsRecipeAllowed already returns true. Armor keeps
    // its own intentional quality-cap model unchanged; every other
    // AP-registered recipe is simply unblocked up to the game's max tier.
    public static int GetCraftingTierOverride(string recipeName, int vanillaResult)
    {
        if (IsArmorRecipe(recipeName, out bool isPrimitive) && !isPrimitive)
            return GetArmorQualityCap(recipeName, vanillaResult);

        return vanillaResult;
    }

    public static void SetStatePath(string path)
    {
        foreach (string category in new List<string>(CategoryLevels.Keys))
            CategoryLevels[category] = 0;

        statePath = path;

        if (string.IsNullOrWhiteSpace(statePath) || !File.Exists(statePath))
            return;

        try
        {
            foreach (string line in File.ReadAllLines(statePath))
            {
                string trimmed = line.Trim();

                if (trimmed.Length == 0)
                    continue;

                int separator = trimmed.IndexOf('=');

                if (separator < 0)
                    continue;

                string category = trimmed.Substring(0, separator).Trim();
                string valueText = trimmed.Substring(separator + 1).Trim();

                if (CategoryLevels.ContainsKey(category) && int.TryParse(valueText, out int level))
                    CategoryLevels[category] = level;
            }
        }
        catch (Exception ex)
        {
            Debug.LogError("[APtest] Failed to load AP recipe progression state: " + ex.Message);
        }
    }

    public static void IncrementCategoryLevel(string category)
    {
        if (!CategoryLevels.ContainsKey(category))
        {
            Debug.LogWarning("[APtest] Unknown AP recipe progression category: " + category);
            return;
        }

        CategoryLevels[category]++;

        SaveState();
    }

    private static void SaveState()
    {
        if (string.IsNullOrWhiteSpace(statePath))
            return;

        try
        {
            List<string> lines = new List<string>();

            foreach (KeyValuePair<string, int> pair in CategoryLevels)
                lines.Add(pair.Key + "=" + pair.Value);

            File.WriteAllLines(statePath, lines);
        }
        catch (Exception ex)
        {
            Debug.LogError("[APtest] Failed to save AP recipe progression state: " + ex.Message);
        }
    }
}

[HarmonyPatch(typeof(Recipe), "IsUnlocked")]
public class RecipeApGatePatch
{
    public static void Postfix(Recipe __instance, ref bool __result)
    {
        __result = ApRecipeGate.IsRecipeAllowed(__instance.GetName(), __result);
    }
}

[HarmonyPatch(typeof(EntityTrader), "PopulateActiveQuests")]
public class TraderQuestVisibilityPatch
{
    public static void Prefix(EntityTrader __instance, EntityPlayer player, ref int currentTier, int questFactionPoints = -1)
    {
        if (__instance == null || player == null || player.QuestJournal == null)
            return;

        int biomeLevel = ApRecipeGate.GetCategoryLevel("biome_gear");
        int apMaximumTier = ApQuestDialogueTier.GetMaximumQuestTier(biomeLevel);

        Debug.Log(
            "[APtest QuestDebug] PopulateActiveQuests Prefix: " +
            "trader=" + __instance.entityId +
            ", incomingTier=" + currentTier +
            ", factionPoints=" + questFactionPoints +
            ", biomeLevel=" + biomeLevel +
            ", apMaximumTier=" + apMaximumTier
        );

        currentTier = apMaximumTier;

        Debug.Log(
            "[APtest QuestDebug] PopulateActiveQuests Prefix result: " +
            "trader=" + __instance.entityId +
            ", currentTier=" + currentTier
        );
    }

    public static void Postfix(EntityTrader __instance, List<Quest> __result)
    {
        ApQuestVisibility.FilterQuestList(__result);

        ApQuestDebug.LogQuestList(
            "PopulateActiveQuests result",
            __instance,
            __result
        );
    }
}

public static class ApQuestVisibility
{
    public static bool IsAllowed(Quest quest)
    {
        if (quest == null || quest.QuestClass == null)
            return false;

        int biomeMaximumTier = Math.Min(
            5,
            Math.Max(
                1,
                ApRecipeGate.GetCategoryLevel("biome_gear") + 1
            )
        );

        if (quest.QuestClass.DifficultyTier <= biomeMaximumTier)
            return true;

        return (
            ApRecipeGate.GetCategoryLevel("biome_gear") >= 4 &&
            quest.QuestClass.DifficultyTier == 6 &&
            string.Equals(quest.ID, "tier6_clear_infested", StringComparison.OrdinalIgnoreCase) &&
            quest.QuestClass.ExtraTags.Test_AnySet(
                FastTags<TagGroup.Global>.Parse("infested")
            )
        );
    }

    public static void FilterQuestList(List<Quest> quests)
    {
        if (quests != null)
            quests.RemoveAll(quest => !IsAllowed(quest));
    }
}

public static class ApQuestDialogueTier
{
    public static int GetMaximumQuestTier(int biomeLevel)
    {
        int biomeMaximumTier = Math.Min(5, Math.Max(1, biomeLevel + 1));

        return biomeLevel >= 4 ? 6 : biomeMaximumTier;
    }

    public static int GetAuthorizedTier(
        QuestJournal journal,
        byte factionId,
        int offset = 0,
        bool allowExtraTierOverMax = false
    )
    {
        int vanillaTier = journal.GetCurrentFactionTier(
            factionId,
            offset,
            allowExtraTierOverMax
        );
        int biomeLevel = ApRecipeGate.GetCategoryLevel("biome_gear");
        int apAuthorizedTier = GetMaximumQuestTier(biomeLevel);

        Debug.Log(
            "[APtest QuestDebug] Dialogue tier call: " +
            "source=shared helper" +
            "vanillaTier=" + vanillaTier +
            ", biomeLevel=" + biomeLevel +
            ", apAuthorizedTier=" + apAuthorizedTier
        );

        return apAuthorizedTier;
    }

    public static int GetAuthorizedTierHighest(
        QuestJournal journal,
        byte factionId,
        int offset = 0,
        bool allowExtraTierOverMax = false
    )
    {
        int result = GetAuthorizedTier(journal, factionId, offset, allowExtraTierOverMax);
        Debug.Log("[APtest QuestDebug] Dialogue check=QuestTierHighest effectiveTier=" + result);
        return result;
    }

    public static int GetAuthorizedTierStandard(
        QuestJournal journal,
        byte factionId,
        int offset = 0,
        bool allowExtraTierOverMax = false
    )
    {
        int result = GetAuthorizedTier(journal, factionId, offset, allowExtraTierOverMax);
        Debug.Log("[APtest QuestDebug] Dialogue check=QuestTier effectiveTier=" + result);
        return result;
    }

    public static int GetAuthorizedTierAvailable(
        QuestJournal journal,
        byte factionId,
        int offset = 0,
        bool allowExtraTierOverMax = false
    )
    {
        int result = GetAuthorizedTier(journal, factionId, offset, allowExtraTierOverMax);
        Debug.Log("[APtest QuestDebug] Dialogue check=QuestsAvailable effectiveTier=" + result);
        return result;
    }

    public static IEnumerable<CodeInstruction> ReplaceFactionTierCall(
        IEnumerable<CodeInstruction> instructions,
        MethodInfo authorizedTierMethod,
        string patchName
    )
    {
        MethodInfo factionTierMethod = AccessTools.Method(
            typeof(QuestJournal),
            nameof(QuestJournal.GetCurrentFactionTier)
        );
        int replacements = 0;

        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && method == factionTierMethod)
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = authorizedTierMethod;
                replacements++;
            }

            yield return instruction;
        }

        Debug.Log(
            "[APtest QuestDebug] Dialogue transpiler=" +
            patchName +
            ", GetCurrentFactionTier replacements=" +
            replacements
        );
    }
}

public static class ApQuestDebug
{
    public static int GetVanillaTier(EntityPlayer player, EntityNPC talkingTo)
    {
        EntityTrader trader = talkingTo as EntityTrader;
        if (player == null || trader == null || trader.NPCInfo == null)
            return -1;

        return player.QuestJournal.GetCurrentFactionTier(trader.NPCInfo.QuestFaction);
    }

    public static int GetApTier()
    {
        return ApQuestDialogueTier.GetMaximumQuestTier(
            ApRecipeGate.GetCategoryLevel("biome_gear")
        );
    }

    public static void LogDialogueCheck(
        string checkName,
        BaseDialogRequirement requirement,
        EntityPlayer player,
        EntityNPC talkingTo,
        bool? result = null
    )
    {
        int biomeLevel = ApRecipeGate.GetCategoryLevel("biome_gear");
        int vanillaTier = GetVanillaTier(player, talkingTo);
        string resultText = result.HasValue ? ", result=" + result.Value : "";

        Debug.Log(
            "[APtest QuestDebug] Dialogue check=" +
            checkName +
            ", requestedTier=" +
            (requirement == null ? "(null)" : requirement.Value) +
            ", vanillaTier=" +
            vanillaTier +
            ", biomeLevel=" +
            biomeLevel +
            ", apAuthorizedTier=" +
            GetApTier() +
            ", effectiveTierSource=transpiler" +
            resultText
        );
    }

    public static void LogQuestList(
        string source,
        EntityTrader trader,
        List<Quest> quests
    )
    {
        if (trader == null)
        {
            Debug.Log("[APtest QuestDebug] " + source + ": trader=null");
            return;
        }

        if (quests == null)
        {
            Debug.Log(
                "[APtest QuestDebug] " +
                source +
                ": trader=" + trader.entityId +
                ", activeQuests=null"
            );
            return;
        }

        Debug.Log(
            "[APtest QuestDebug] " +
            source +
            ": trader=" + trader.entityId +
            ", activeQuestsCount=" + quests.Count
        );

        foreach (Quest quest in quests)
        {
            if (quest == null)
            {
                Debug.Log("[APtest QuestDebug] quest=null");
                continue;
            }

            string questId = "(unknown)";
            string questClassName = "(unknown)";
            int difficultyTier = -1;

            try
            {
                questId = quest.ID ?? "(null)";
                if (quest.QuestClass != null)
                {
                    questClassName = quest.QuestClass.Name ?? "(null)";
                    difficultyTier = quest.QuestClass.DifficultyTier;
                }
            }
            catch (Exception ex)
            {
                Debug.Log(
                    "[APtest QuestDebug] quest metadata error: " +
                    ex.GetType().Name
                );
            }

            Debug.Log(
                "[APtest QuestDebug] quest: id=" +
                questId +
                ", difficultyTier=" +
                difficultyTier +
                ", class=" +
                questClassName
            );
        }
    }
}

[HarmonyPatch(typeof(EntityTrader), "SetupActiveQuestsForPlayer")]
public static class TraderSetupQuestDebugPatch
{
    public static void Postfix(EntityTrader __instance, EntityPlayer player)
    {
        ApQuestDebug.LogQuestList(
            "SetupActiveQuestsForPlayer/PopulateActiveQuests generated",
            __instance,
            __instance == null ? null : __instance.activeQuests
        );
    }
}

[HarmonyPatch(typeof(EntityTrader), "SetActiveQuests")]
public static class TraderSetActiveQuestDebugPatch
{
    public static void Postfix(EntityTrader __instance)
    {
        ApQuestVisibility.FilterQuestList(
            __instance == null ? null : __instance.activeQuests
        );

        ApQuestDebug.LogQuestList(
            "SetActiveQuests network supplied",
            __instance,
            __instance == null ? null : __instance.activeQuests
        );
    }
}

[HarmonyPatch(typeof(EntityTrader), "ClearActiveQuests")]
public static class TraderClearActiveQuestDebugPatch
{
    public static void Postfix(EntityTrader __instance, int playerID)
    {
        Debug.Log(
            "[APtest QuestDebug] ClearActiveQuests: " +
            "trader=" + (__instance == null ? -1 : __instance.entityId) +
            ", playerID=" + playerID
        );
    }
}

[HarmonyPatch(typeof(DialogRequirementQuestTierHighest), "CheckRequirement")]
public static class DialogRequirementQuestTierHighestPatch
{
    public static void Prefix(
        DialogRequirementQuestTierHighest __instance,
        EntityPlayer player,
        EntityNPC talkingTo
    )
    {
        ApQuestDebug.LogDialogueCheck(
            nameof(DialogRequirementQuestTierHighest),
            __instance,
            player,
            talkingTo
        );
    }

    public static void Postfix(
        DialogRequirementQuestTierHighest __instance,
        EntityPlayer player,
        EntityNPC talkingTo,
        bool __result
    )
    {
        ApQuestDebug.LogDialogueCheck(
            nameof(DialogRequirementQuestTierHighest) + " result",
            __instance,
            player,
            talkingTo,
            __result
        );
    }

    public static IEnumerable<CodeInstruction> Transpiler(
        IEnumerable<CodeInstruction> instructions
    )
    {
        return ApQuestDialogueTier.ReplaceFactionTierCall(
            instructions,
            AccessTools.Method(
                typeof(ApQuestDialogueTier),
                nameof(ApQuestDialogueTier.GetAuthorizedTierHighest)
            ),
            nameof(DialogRequirementQuestTierHighestPatch)
        );
    }
}

[HarmonyPatch(typeof(DialogRequirementQuestTier), "CheckRequirement")]
public static class DialogRequirementQuestTierPatch
{
    public static void Prefix(
        DialogRequirementQuestTier __instance,
        EntityPlayer player,
        EntityNPC talkingTo
    )
    {
        ApQuestDebug.LogDialogueCheck(
            nameof(DialogRequirementQuestTier),
            __instance,
            player,
            talkingTo
        );
    }

    public static void Postfix(
        DialogRequirementQuestTier __instance,
        EntityPlayer player,
        EntityNPC talkingTo,
        bool __result
    )
    {
        ApQuestDebug.LogDialogueCheck(
            nameof(DialogRequirementQuestTier) + " result",
            __instance,
            player,
            talkingTo,
            __result
        );
    }

    public static IEnumerable<CodeInstruction> Transpiler(
        IEnumerable<CodeInstruction> instructions
    )
    {
        return ApQuestDialogueTier.ReplaceFactionTierCall(
            instructions,
            AccessTools.Method(
                typeof(ApQuestDialogueTier),
                nameof(ApQuestDialogueTier.GetAuthorizedTierStandard)
            ),
            nameof(DialogRequirementQuestTierPatch)
        );
    }
}

[HarmonyPatch(typeof(DialogRequirementQuestsAvailable), "CheckRequirement")]
public static class DialogRequirementQuestsAvailablePatch
{
    public static void Prefix(
        DialogRequirementQuestsAvailable __instance,
        EntityPlayer player,
        EntityNPC talkingTo
    )
    {
        ApQuestDebug.LogDialogueCheck(
            nameof(DialogRequirementQuestsAvailable),
            __instance,
            player,
            talkingTo
        );
    }

    public static void Postfix(
        DialogRequirementQuestsAvailable __instance,
        EntityPlayer player,
        EntityNPC talkingTo,
        bool __result
    )
    {
        ApQuestDebug.LogDialogueCheck(
            nameof(DialogRequirementQuestsAvailable) + " result",
            __instance,
            player,
            talkingTo,
            __result
        );
    }

    public static IEnumerable<CodeInstruction> Transpiler(
        IEnumerable<CodeInstruction> instructions
    )
    {
        return ApQuestDialogueTier.ReplaceFactionTierCall(
            instructions,
            AccessTools.Method(
                typeof(ApQuestDialogueTier),
                nameof(ApQuestDialogueTier.GetAuthorizedTierAvailable)
            ),
            nameof(DialogRequirementQuestsAvailablePatch)
        );
    }
}

[HarmonyPatch(typeof(Recipe), "GetCraftingTier")]
public class ArmorCraftingTierPatch
{
    public static void Postfix(Recipe __instance, ref int __result)
    {
        __result = ApRecipeGate.GetCraftingTierOverride(__instance.GetName(), __result);
    }
}

// AddRecipeToCraftAtIndex is the single point every crafting entry path
// (AddItemToQueue overloads, AddRecipeToCraft) funnels through before a
// recipe is written into a craft stack, and it does not call
// Recipe.IsUnlocked itself, so it bypasses the RecipeApGatePatch above.
[HarmonyPatch(typeof(XUiC_CraftingQueue), "AddRecipeToCraftAtIndex")]
public class RecipeApGateQueuePatch
{
    public static bool Prefix(Recipe _recipe, ref bool __result)
    {
        if (_recipe == null)
            return true;

        string recipeName = _recipe.GetName();

        if (ApRecipeGate.IsRecipeAllowed(recipeName, true))
            return true;

        Debug.Log(
            "[APtest] Blocked crafting queue insert of AP-locked recipe: " +
            recipeName
        );

        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(QuestEventManager), "GetQuestList")]
public static class QuestEventManagerGetQuestListDebugPatch
{
    public static void Postfix(
        int npcEntityID,
        int playerEntityID,
        List<Quest> __result
    )
    {
        ApQuestVisibility.FilterQuestList(__result);

        Debug.Log(
            "[APtest QuestDebug] QuestEventManager.GetQuestList: " +
            "npc=" + npcEntityID +
            ", player=" + playerEntityID +
            ", result=" + (__result == null ? "null" : "non-null")
        );
    }
}

[HarmonyPatch(typeof(QuestEventManager), "SetupQuestList")]
public static class QuestEventManagerSetupQuestListDebugPatch
{
    public static void Postfix(
        EntityTrader npc,
        int playerEntityID,
        List<Quest> questList
    )
    {
        ApQuestDebug.LogQuestList(
            "QuestEventManager.SetupQuestList generated/cache store",
            npc,
            questList
        );
    }
}
