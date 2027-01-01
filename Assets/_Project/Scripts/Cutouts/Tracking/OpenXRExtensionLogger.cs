using System;
using System.Collections;
using UnityEngine;
using UnityEngine.XR.OpenXR;

public sealed class OpenXRExtensionLogger : MonoBehaviour
{
    private IEnumerator Start()
    {
        yield return new WaitForSecondsRealtime(1f);

        try
        {
            string[] available = OpenXRRuntime.GetAvailableExtensions();
            string[] enabled = OpenXRRuntime.GetEnabledExtensions();

            Debug.Log($"[PoARtalXR] Available ({available.Length}): {string.Join(", ", available)}");
            Debug.Log($"[PoARtalXR] Enabled ({enabled.Length}): {string.Join(", ", enabled)}");

            foreach (string ext in available)
            {
                string lower = ext.ToLowerInvariant();
                if (lower.Contains("motion") || lower.Contains("track") ||
                    lower.Contains("object") || lower.Contains("ext_dev") ||
                    lower.Contains("pico") || lower.Contains("bd_"))
                {
                    Debug.Log($"[PoARtalXR] Candidate: {ext}");
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PoARtalXR] Failed to query extensions: " + e.Message);
        }
    }
}
