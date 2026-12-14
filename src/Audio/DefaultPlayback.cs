using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace G600Studio.Audio;

internal static class DefaultPlayback
{
    public static void Set(string id)
    {
        var policy = (IPolicyConfig)new PolicyConfigClient();
        try
        {
            // Keep the user's separate voice-call preference.
            policy.SetDefaultEndpoint(id, Role.Console);
            policy.SetDefaultEndpoint(id, Role.Multimedia);
        }
        finally { Marshal.ReleaseComObject(policy); }
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }

    // Undocumented Windows IPolicyConfig. The first ten slots are never called.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, Role role);
    }
}
