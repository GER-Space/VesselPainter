using System.Diagnostics;

namespace VesselPainter
{
    internal static class Log
    {
        internal static void UserInfo(string message)
        {
            UnityEngine.Debug.Log("VesselPainter: " + message);
        }

        internal static void UserWarning(string message)
        {
            UnityEngine.Debug.LogWarning("VesselPainter: " + message);
        }

        [Conditional("DEBUG")]
        internal static void Normal(string message)
        {
            UnityEngine.Debug.Log("VesselPainter: " + message);
        }
    }
}
