namespace PowerToysGameGuard.Setup;

/// <summary>
/// Named events the running guard listens on. Setup uses Quit to stop it cleanly (so it
/// restores PowerToys itself) before replacing the exe; a second launch uses ShowSettings,
/// so clicking the Start menu entry while the guard sits in the tray opens its window
/// instead of doing nothing.
/// </summary>
internal static class InstanceSignals
{
    internal const string QuitEventName = @"Local\PowerToysGameGuard.Quit";
    internal const string ShowSettingsEventName = @"Local\PowerToysGameGuard.ShowSettings";

    /// <summary>Sets the event if a running guard created it. Returns false when none listens.</summary>
    internal static bool Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out EventWaitHandle? handle))
        {
            return false;
        }

        using (handle)
        {
            return handle.Set();
        }
    }

    /// <summary>
    /// Creates the event and runs <paramref name="onSignal"/> on the UI thread each time it
    /// is set. The returned objects must stay alive for as long as the guard listens.
    /// </summary>
    internal static IDisposable Listen(string name, SynchronizationContext ui, Action onSignal)
    {
        var handle = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(
            handle,
            (_, _) => ui.Post(_ => onSignal(), null),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        return new Listener(handle, wait);
    }

    private sealed class Listener(EventWaitHandle handle, RegisteredWaitHandle wait) : IDisposable
    {
        public void Dispose()
        {
            wait.Unregister(null);
            handle.Dispose();
        }
    }
}
