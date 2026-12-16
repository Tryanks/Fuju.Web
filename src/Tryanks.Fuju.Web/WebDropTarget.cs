using Fuju.Input;
using Fuju.Platform;
using Tryanks.Fuju.Web.Input;
using Tryanks.Fuju.Web.Interop;

namespace Tryanks.Fuju.Web;

/// <summary>
/// An incoming drag reports only the Files format until drop. Its temporary list of browser files lives
/// until the handler finishes, even if the user starts another drag in the meantime.
/// </summary>
internal abstract class WebDropTarget(IDropEvents events)
{
    private FileDrag? _drag;
    private int _sequence;

    internal int Deliver(int phase, double x, double y, int copy, int modifiers, int batch, int sequence)
    {
        var position = new Point((float)x, (float)y);
        DragEffects allowed = copy == 1 ? DragEffects.Copy : DragEffects.None;
        KeyModifiers keys = KeyMap.Modifiers(modifiers);
        if (phase == 0)
        {
            _sequence = sequence;
            return (int)events.DragEnter(_drag = new FileDrag(this), position, allowed, keys);
        }
        if (_drag is not { } drag || _sequence != sequence)
        {
            if (phase == 3 && batch > 0)
                Release(batch);
            return 0;
        }
        if (phase == 1)
            return (int)events.DragOver(position, allowed, keys);

        _drag = null;
        if (phase == 3 && batch > 0)
        {
            drag.Batch = batch;
            return (int)events.Drop(position, allowed, keys);
        }

        events.DragLeave();
        return 0;
    }

    protected abstract Task<StorageItem[]?> ReadAsync(int batch);

    protected abstract void Release(int batch);

    private sealed class FileDrag(WebDropTarget target) : IPlatformDragData
    {
        private Task<StorageItem[]?>? _items;

        public int Batch { get; set; }

        public DataFormat[] Formats { get; } = [DataFormat.Files];

        public IPlatformDragSource? LocalSource => null;

        public async ValueTask<object?> ReadAsync(DataFormat format, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Batch == 0 || format != DataFormat.Files)
                return null;

            // Each read may be cancelled independently. Only the names and handles are requested here.
            _items ??= target.ReadAsync(Batch);
            return await _items.WaitAsync(cancellationToken).ConfigureAwait(true);
        }

        public void Dispose()
        {
            if (Batch != 0)
                target.Release(Batch);
            Batch = 0;
        }
    }
}

internal sealed class PageDropTarget(WebFiles files, IDropEvents events) : WebDropTarget(events)
{
    protected override Task<StorageItem[]?> ReadAsync(int batch)
    {
        int request = files.Begin(CancellationToken.None, out Task<WebFiles.Answer> answer);
        Browser.fuju_domweb_drop_read(request, batch);
        return files.ItemsAsync(answer);
    }

    protected override void Release(int batch) => Browser.fuju_domweb_file_release(batch);
}
