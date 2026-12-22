using System;
using System.Diagnostics;
using System.Threading;
using UnityEngine;

/// <summary>
/// Windows single-instance guard for the pet.
///
/// A named mutex makes the first player the primary instance. Any later launch - whether the
/// user clicked StarryDeskPet.exe directly or the SplashLauncher.exe shim - signals the primary
/// through a named event and terminates itself before its splash or window is painted. The
/// primary reacts to the event on its main thread by bringing the pet window back (undoing
/// tray / edge / fullscreen hiding), so clicking the exe again always "opens" the pet that is
/// already running instead of spawning a duplicate process.
/// </summary>
public static class PetSingleInstance
{
    private const string MutexName = @"Local\StarryDeskPet.SingleInstance.v1";
    private const string ShowEventName = @"Local\StarryDeskPet.ShowRequest.v1";

    private static Mutex _mutex;
    private static EventWaitHandle _showEvent;
    private static Thread _watcher;
    private static volatile bool _wakeRequested;
    private static volatile bool _shutdown;
    private static bool _isPrimary;
    private static bool _initialized;

    public static bool IsPrimary { get { return _isPrimary; } }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
    private static void AcquireBeforeSplash()
    {
        if (Application.isEditor) return;
        // Diagnostic / automated test escape hatch: keep the normal single-instance behaviour
        // for every user launch, but let a harness run beside an already running pet if needed.
        if (PetLaunchArgs.Has("-allow-multi")) { _isPrimary = true; return; }

        Initialize();
        if (_isPrimary) return;

        SignalExisting();
        ShutdownImmediately();
    }

    private static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            bool created;
            _mutex = new Mutex(true, MutexName, out created);
            _isPrimary = created;
        }
        catch (Exception e)
        {
            // A broken mutex must never prevent the app from starting.
            _isPrimary = true;
            UnityEngine.Debug.LogWarning("[SingleInstance] mutex failed, continuing as primary: " + e.Message);
        }

        if (!_isPrimary) return;

        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _watcher = new Thread(WatchLoop) { IsBackground = true, Name = "PetSingleInstance" };
            _watcher.Start();
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning("[SingleInstance] show event failed: " + e.Message);
        }
        UnityEngine.Debug.Log("[SingleInstance] primary instance acquired");
    }

    private static void WatchLoop()
    {
        while (!_shutdown)
        {
            try
            {
                if (_showEvent != null && _showEvent.WaitOne(500))
                {
                    if (_shutdown) break;
                    _wakeRequested = true;
                }
            }
            catch (Exception) { }
        }
    }

    private static void SignalExisting()
    {
        try
        {
            // Opens the primary's event, or creates it signaled when the primary has not created
            // its copy yet; either way the next WaitOne on the primary observes it.
            using (var ev = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                ev.Set();
        }
        catch (Exception) { }
    }

    private static void ShutdownImmediately()
    {
        try { Application.Quit(0); } catch { }
        // BeforeSplashScreen runs before the player loop exists, where Quit can be deferred to
        // frame 1 (which would flash the splash / window of the duplicate). Kill right here.
        try
        {
            var self = Process.GetCurrentProcess();
            if (!self.HasExited) self.Kill();
        }
        catch (Exception) { }
    }

    /// <summary>Creates the tiny runner that turns a wake signal into a visible pet.</summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallRunner()
    {
        if (Application.isEditor || !_isPrimary) return;
        var go = new GameObject("PetSingleInstance");
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.AddComponent<PetSingleInstanceRunner>();
    }

    internal static void Tick()
    {
        if (!_wakeRequested) return;
        _wakeRequested = false;
        ShowPet();
    }

    private static void ShowPet()
    {
        try
        {
            UnityEngine.Debug.Log("[SingleInstance] second launch detected -> showing existing pet");
            var perf = PetPerformance.Instance;
            if (perf != null)
                perf.ShowPetFromExternalRequest();
            else
                PetVisibility.SetVisible(true);
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning("[SingleInstance] show failed: " + e.Message);
        }
    }
}

public class PetSingleInstanceRunner : MonoBehaviour
{
    private void Update() { PetSingleInstance.Tick(); }
}
