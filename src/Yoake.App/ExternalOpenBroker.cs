using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Yoake.App;

// Scope ownership to the user settings directory, keeping independent portable
// installations and explicit acceptance profiles isolated. No UI on this thread.
internal sealed class ExternalOpenBroker : IDisposable
{
    private readonly string _name;
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop=new();
    private readonly ConcurrentQueue<string[]> _pending=new();
    public bool IsPrimary {get;}
    public event Action? RequestAvailable;
    public ExternalOpenBroker(string profile)
    {
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(profile).ToUpperInvariant())));
        _name="Yoake.Open."+key;
        _mutex=new Mutex(false,@"Local\"+_name);
        try{IsPrimary=_mutex.WaitOne(0);}catch(AbandonedMutexException){IsPrimary=true;}
        if(IsPrimary)_=ListenAsync();
    }
    public bool TryTake(out string[] request)=>_pending.TryDequeue(out request!);
    public void Forward(IReadOnlyList<string> paths)
    {
        if(paths.Count>128)throw new ArgumentException("Too many files in one open request.");
        using var pipe=new NamedPipeClientStream(".",_name,PipeDirection.InOut,PipeOptions.CurrentUserOnly);
        pipe.Connect(5000);
        using var writer=new BinaryWriter(pipe,Encoding.UTF8,leaveOpen:true);
        writer.Write(paths.Count);
        foreach(var path in paths)writer.Write(path);
        writer.Flush();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ack=new byte[1];
        if(pipe.ReadAsync(ack.AsMemory(),timeout.Token).AsTask().GetAwaiter().GetResult()!=1||ack[0]!=1)
            throw new IOException("The running Yoake instance did not accept the files.");
    }
    private async Task ListenAsync()
    {
        var token=_stop.Token;
        while(!token.IsCancellationRequested)
        {
            try
            {
                using var pipe=new NamedPipeServerStream(_name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var reader=new BinaryReader(pipe,Encoding.UTF8,leaveOpen:true);
                var count=reader.ReadInt32();
                if(count<0||count>128)continue;
                var files=new string[count];
                for(var i=0;i<count;i++)files[i]=reader.ReadString();
                if(files.Any(path=>!Path.IsPathFullyQualified(path)||path.Length>32767))continue;
                _pending.Enqueue(files);
                pipe.WriteByte(1);pipe.Flush();
                RequestAvailable?.Invoke();
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){break;}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if(token.IsCancellationRequested)break;
                System.Diagnostics.Debug.WriteLine(error);
                try{await Task.Delay(100,token).ConfigureAwait(false);}catch(OperationCanceledException){break;}
            }
        }
    }
    public void Dispose()
    {
        _stop.Cancel();
        if(IsPrimary)_mutex.ReleaseMutex();
        _mutex.Dispose();
        _stop.Dispose();
    }
}
