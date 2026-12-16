using Fuju.Platform;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>The served page reports each drag over the socket and uses the most recent answer for its cursor.</summary>
internal sealed class RemoteDropTarget : WebDropTarget
{
    private readonly RemoteServices _services;
    private readonly int _surface;
    private int _effect;

    internal RemoteDropTarget(RemoteServices services, int surface, IDropEvents events) : base(events)
    {
        _services = services;
        _surface = surface;
        services.Send(w => w.Start(RemoteProtocol.EnableDrop).I32(surface));
    }

    internal void Deliver(PageCallback message)
    {
        int phase = message.Int(1), sequence = message.Int(7);
        if ((uint)phase > 3 || sequence <= 0)
            return;
        int effect = Deliver(phase, message.Numbers[2], message.Numbers[3], message.Int(4), message.Int(5), message.Int(6), sequence);
        if (phase == 0 || (phase == 1 && effect != _effect))
        {
            _effect = effect;
            _services.Send(w => w.Start(RemoteProtocol.DropEffect).I32(_surface).I32(sequence).U8((byte)effect));
        }
    }

    protected override Task<StorageItem[]?> ReadAsync(int batch)
    {
        int request = _services.BeginFile(CancellationToken.None, tellPageOnCancel: false, out Task<WebFiles.Answer> answer);
        _services.Send(w => w.Start(RemoteProtocol.ReadDrop).I32(request).I32(batch));
        return RemoteFiles.ItemsAsync(_services, answer);
    }

    protected override void Release(int batch) => _services.Send(w => w.Start(RemoteProtocol.FileRelease).I32(batch));
}
