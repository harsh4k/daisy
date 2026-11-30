using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Oliver.Voice
{
    internal static class AudioDeviceDiscovery
    {
        public static string ShortEndpoint(string endpointId)
        {
            if (string.IsNullOrEmpty(endpointId)) return "none";
            return endpointId.Length <= 18 ? endpointId : endpointId.Substring(endpointId.Length - 18);
        }

        public static void RefreshLoopback(IAudioDeviceEnumerator enumerator, ref string currentId, ref InputEndpoint loopback)
        {
            IAudioDevice render = null;
            try
            {
                enumerator.GetDefaultAudioEndpoint(0, 0, out render);
                string id;
                render.GetId(out id);
                if (loopback != null && string.Equals(currentId, id, StringComparison.OrdinalIgnoreCase)) return;
                if (loopback != null) { loopback.Dispose(); loopback = null; currentId = null; }
                loopback = new InputEndpoint(render, loopback: true);
                currentId = id;
            }
            catch (COMException)
            {
                if (loopback != null) { loopback.Dispose(); loopback = null; currentId = null; }
            }
            finally { if (render != null) Marshal.ReleaseComObject(render); }
        }

        public static string WindowsDefaultEndpoint(IAudioDeviceEnumerator enumerator, int direction)
        {
            IAudioDevice device = null;
            try
            {
                enumerator.GetDefaultAudioEndpoint(direction, 0, out device);
                string id;
                device.GetId(out id);
                return id;
            }
            catch (COMException) { return null; }
            finally { if (device != null) Marshal.ReleaseComObject(device); }
        }

        public static void RefreshCaptureEndpoints(IAudioDeviceEnumerator enumerator, Dictionary<string, InputEndpoint> inputs)
        {
            IAudioDeviceCollection collection;
            enumerator.EnumAudioEndpoints(1, 1, out collection);
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                uint count;
                collection.GetCount(out count);
                for (uint index = 0; index < count; index++)
                {
                    IAudioDevice device = null;
                    try
                    {
                        collection.Item(index, out device);
                        string id;
                        device.GetId(out id);
                        active.Add(id);
                        if (!inputs.ContainsKey(id)) inputs.Add(id, new InputEndpoint(device));
                    }
                    catch (COMException) { /* Try this endpoint again on the next scan. */ }
                    finally { if (device != null) Marshal.ReleaseComObject(device); }
                }
            }
            finally { Marshal.ReleaseComObject(collection); }
            foreach (var stale in inputs.Keys.Where(id => !active.Contains(id)).ToArray())
            {
                inputs[stale].Dispose();
                inputs.Remove(stale);
            }
        }
    }
}
