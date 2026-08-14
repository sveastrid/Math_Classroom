using UnityEditor;
using UnityEngine;

/// <summary>
/// Finishes the Meta-side half of the passthrough, shared-anchor and boundaryless conversions.
///
/// Everything else in the MR conversion lives in files that can be edited directly
/// (scenes, URP assets, ProjectSettings, AndroidManifest.xml). OVRProjectConfig cannot —
/// it is a ScriptableObject the Meta XR SDK creates on demand inside the package folder,
/// so it has to be written from the Editor. Without it:
///
///   * Meta > Tools > Android Manifest Tool regenerates AndroidManifest.xml WITHOUT the
///     passthrough feature tag, WITHOUT the two anchor permissions and WITHOUT the boundary
///     visibility permission, silently undoing Assets/Plugins/Android/AndroidManifest.xml.
///   * Meta's Project Setup Tool reports a Required failure for MR apps that still use the
///     black system splash background.
///
/// Runs once automatically, and is re-runnable from the menu.
/// </summary>
[InitializeOnLoad]
public static class MRPassthroughSetup
{
    // Bumped when the settings this writes change, so an Editor that is already open picks
    // them up on the next domain reload instead of only after a restart (SessionState is
    // per-Editor-session, not per-domain-reload).
    const string AppliedKey = "MathClassroom.MRPassthroughSetup.Applied.v3";

    static MRPassthroughSetup()
    {
        if (SessionState.GetBool(AppliedKey, false)) return;
        SessionState.SetBool(AppliedKey, true);

        // Defer: OVRProjectConfig touches the AssetDatabase, which is not safe from a
        // static constructor during domain reload.
        EditorApplication.delayCall += () => Apply(false);
    }

    [MenuItem("Math Classroom/MR/Configure Meta Passthrough Project Config")]
    static void ApplyFromMenu() => Apply(true);

    static void Apply(bool verbose)
    {
        var config = OVRProjectConfig.CachedProjectConfig;
        if (config == null)
        {
            Debug.LogWarning("MRPassthroughSetup: could not load OVRProjectConfig. Is the Meta XR Core SDK installed?");
            return;
        }

        bool changed = false;

        // Required, not Supported: this build is MR-only, matching
        // android:required="true" on com.oculus.feature.PASSTHROUGH in the manifest.
        if (config.insightPassthroughSupport != OVRProjectConfig.FeatureSupport.Required)
        {
            config.insightPassthroughSupport = OVRProjectConfig.FeatureSupport.Required;
            changed = true;
        }

        // Shared spatial anchors (ClassroomAnchor.cs). These two toggles are the only source
        // of com.oculus.permission.USE_ANCHOR_API and .IMPORT_EXPORT_IOT_MAP_DATA in the
        // manifest — OVRManifestPreprocessor writes them from here, and with the toggles off
        // it actively REMOVES them again. AnchorSupport is a two-state enum (Disabled/Enabled),
        // unlike the FeatureSupport tri-states around it.
        if (config.anchorSupport != OVRProjectConfig.AnchorSupport.Enabled)
        {
            config.anchorSupport = OVRProjectConfig.AnchorSupport.Enabled;
            changed = true;
        }

        if (config.sharedAnchorSupport != OVRProjectConfig.FeatureSupport.Required)
        {
            config.sharedAnchorSupport = OVRProjectConfig.FeatureSupport.Required;
            changed = true;
        }

        // Deliberately NOT enabling colocationSessionSupport. The Bluetooth/wifi nearby-session
        // discovery it adds is a second matchmaking layer next to the Relay room code, and this
        // app already has one — see classroomAnchorUpdate.md §6.8.

        // Boundaryless (PassthroughController.SetPassthrough). Lets the app ask the runtime to
        // stop drawing the Guardian grid so students can walk the real classroom. Exactly like
        // the two anchor toggles above, this is the ONLY source of
        // com.oculus.permission.BOUNDARY_VISIBILITY in the manifest — OVRManifestPreprocessor
        // writes it from here (:1029-1039), and with the toggle at None it removes it again.
        //
        // Required and Supported produce identical manifest output, since the preprocessor only
        // tests != None. Required to match insightPassthroughSupport above: boundary suppression
        // is a passthrough-only operation and does nothing in VR mode.
        if (config.boundaryVisibilitySupport != OVRProjectConfig.FeatureSupport.Required)
        {
            config.boundaryVisibilitySupport = OVRProjectConfig.FeatureSupport.Required;
            changed = true;
        }

        // Meta treats a black system splash as a Required failure for MR apps — it flashes
        // an opaque black frame before the room fades in.
        if (config.systemLoadingScreenBackground != OVRProjectConfig.SystemLoadingScreenBackground.ContextualPassthrough)
        {
            config.systemLoadingScreenBackground = OVRProjectConfig.SystemLoadingScreenBackground.ContextualPassthrough;
            changed = true;
        }

        // Quest 2 passthrough is greyscale and low resolution; Quest Pro / 3 / 3S are colour.
        // Quest 1 has no useful passthrough and is dropped.
        var wanted = new[]
        {
            OVRProjectConfig.DeviceType.Quest2,
            OVRProjectConfig.DeviceType.QuestPro,
            OVRProjectConfig.DeviceType.Quest3,
            OVRProjectConfig.DeviceType.Quest3S,
        };

        foreach (var device in wanted)
        {
            if (!config.targetDeviceTypes.Contains(device))
            {
                config.targetDeviceTypes.Add(device);
                changed = true;
            }
        }

        if (config.targetDeviceTypes.Remove(OVRProjectConfig.DeviceType.Quest))
        {
            changed = true;
        }

        if (changed)
        {
            OVRProjectConfig.CommitProjectConfig(config);
            Debug.Log("MRPassthroughSetup: OVRProjectConfig updated — passthrough Required, " +
                      "anchors Enabled, shared anchors Required, boundary visibility Required, " +
                      "contextual passthrough splash, Quest 2/Pro/3/3S targets.");
        }
        else if (verbose)
        {
            Debug.Log("MRPassthroughSetup: OVRProjectConfig already configured for passthrough.");
        }
    }
}
