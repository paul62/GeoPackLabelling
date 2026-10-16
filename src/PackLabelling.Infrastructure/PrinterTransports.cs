using System.Net.Sockets;
using FluentFTP;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class TcpPrinterTransport(MarkerOptions options) : IPrinterTransport {
    public async Task SendAsync(byte[] bytes,Guid jobId,CancellationToken ct) {
        using var client=new TcpClient();
        await client.ConnectAsync(options.Host,options.Port,ct);
        await using var stream=client.GetStream();
        await stream.WriteAsync(bytes,ct);
        await stream.FlushAsync(ct);
        // Transport completion is NOT a physical print acknowledgement.
    }
}
public sealed class FtpPrinterTransport(MarkerOptions options) : IPrinterTransport {
    public async Task SendAsync(byte[] bytes,Guid jobId,CancellationToken ct) {
        string user=Environment.GetEnvironmentVariable(options.UserEnvironment??"")??throw new InvalidOperationException("FTP user environment variable is missing.");
        string password=Environment.GetEnvironmentVariable(options.PasswordEnvironment??"")??throw new InvalidOperationException("FTP password environment variable is missing.");
        using var client=new AsyncFtpClient(options.Host,user,password,options.Port);
        client.Config.ConnectTimeout=options.SendTimeoutMs;
        client.Config.ReadTimeout=options.SendTimeoutMs;
        client.Config.DataConnectionReadTimeout=options.SendTimeoutMs;
        client.Config.RetryAttempts=0;
        client.Config.UploadDataType=FtpDataType.Binary;
        await client.Connect(ct);
        string remote=(options.RemotePath??throw new InvalidOperationException("FTP remote path required.")).Replace("{jobId}",jobId.ToString("N"),StringComparison.Ordinal);
        var result=await client.UploadBytes(bytes,remote,FtpRemoteExists.Overwrite,false,token:ct);
        if(result!=FtpStatus.Success)throw new IOException("FTP upload was not completed.");
        await client.Disconnect(ct);
    }
}
