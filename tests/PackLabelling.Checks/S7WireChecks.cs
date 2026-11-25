using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

// Small loopback wire stub, not a Siemens emulator. Exercises the pinned S7.Net+ client.
internal static class S7WireChecks {
    public static async Task RoundTrip() {
        var memory=new S7Checks.Memory();memory.Set(memory.Value("HMI_STS").With(("ServiceModeActive",true)));using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        try {
            var accepted=listener.AcceptTcpClientAsync(deadline.Token).AsTask();
            var options=S7Checks.Options();options.EndpointUrl="s7://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port;
            var trace=new PlcTraceBuffer([options],TimeProvider.System);
            var server=Serve(accepted,memory,deadline.Token);
            await using(var transport=new S7Transport(options,trace:trace)) {
                await transport.ConnectAsync(deadline.Token);var frame=await transport.ReadAsync(deadline.Token);
                if(transport.CpuStatus.Mode!=PlcCpuMode.Run)throw new Exception("S7.Net+ did not read the physical CPU status over SZL.");
                if(frame.ProductCode!="Артикул-123"||frame.RunEpoch!=7||!frame.ProgramRunning)throw new Exception("S7.Net+ wire read differs from native DB.");
                foreach(byte mode in new byte[]{8,8,4,4,8,0,8}) {
                    memory.CpuCode=mode;await transport.ReadAsync(deadline.Token);await transport.PollCpuStatusAsync(deadline.Token);
                    var expected=mode switch{8=>PlcCpuMode.Run,4=>PlcCpuMode.Stop,_=>PlcCpuMode.Unknown};
                    if(transport.CpuStatus.Mode!=expected||transport.CpuStatus.ResponseCode!=mode)throw new Exception("Interleaved DB reads corrupted a CPU status answer.");
                }
                await transport.WriteAsync(new(PlcCommandCode.Apply,42,15,7),deadline.Token);
                await transport.SetServiceOutputAsync("Вакуум",true,deadline.Token);
                var cmd=memory.Value("HMI_CMD");
                if(cmd.Get<uint>("CommandRevision")!=8||cmd.Get<uint>("JobSequence")!=42||!cmd.Get<bool>("ManualVacuum")||memory.BitWrites!=1||
                    !memory.Writes.Select(w=>w.Offset).SequenceEqual([74,70,74]))throw new Exception("S7.Net+ wire command/bit write differs.");
            }
            await server.WaitAsync(deadline.Token);
            var page=trace.Read(options.Id,null,0);
            var received=page.Entries.Single(entry=>entry.Direction==PlcTraceDirection.Rx&&entry.Detail=="DB100.DBB0 · 28 байт");
            if(received.Hex!=Convert.ToHexString(S7NativeCodec.ExpectedHeader())||
                !page.Entries.Any(entry=>entry.Sequence==received.RequestSequence&&entry.Direction==PlcTraceDirection.Tx&&entry.PlcId==options.Id))
                throw new Exception("PLC diagnostic trace did not preserve the raw header bytes and its request identity.");
            foreach(var write in memory.Writes) {
                if(!page.Entries.Any(entry=>entry.Direction==PlcTraceDirection.Tx&&entry.Detail.StartsWith($"DB100.DBB{write.Offset} · ",StringComparison.Ordinal)&&entry.Hex==Convert.ToHexString(write.Bytes)))
                    throw new Exception("PLC diagnostic trace altered or omitted write bytes.");
            }
            if(trace.Read(options.Id,page.Session,page.Cursor).Entries.Length!=0||trace.Read("other",null,0).Entries.Length!=0)
                throw new Exception("PLC diagnostic trace reread delivered packets or leaked another PLC into the current filter.");
        } finally {deadline.Cancel();listener.Stop();}
    }
    private static async Task Serve(Task<TcpClient> accepted,S7Checks.Memory memory,CancellationToken ct) {
        using var client=await accepted;await using var stream=client.GetStream();
        var connect=await Packet(stream,ct);connect[5]=0xD0;await stream.WriteAsync(connect,ct);
        var setup=await Packet(stream,ct);
        await stream.WriteAsync(Reply(setup,[0xF0,0,0,1,0,1,0,0xF0],[]),ct); // 240-byte PDU
        while(true) {
            byte[] request;
            try{request=await Packet(stream,ct);}catch(EndOfStreamException){return;}
            if(request.Length>=17&&request[8]==7) {
                // User-data SZL 0x0424 response. S7.Net+ reads CPU mode at S7 payload byte 37.
                var response=new byte[45];response[0]=3;BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2),45);
                response[4]=2;response[5]=0xF0;response[6]=0x80;response[7]=0x32;response[8]=7;
                response[11]=request[11];response[12]=request[12];BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(13),8);
                BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(15),20);response[44]=memory.CpuCode??8;
                await stream.WriteAsync(response,ct);continue;
            }
            if(request.Length<31)throw new IOException("Short S7 test request.");
            byte function=request[17],kind=request[22];
            int count=BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(23)),db=BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(25));
            int bitAddress=request[28]<<16|request[29]<<8|request[30];int offset=bitAddress/8;
            if(db!=100||request[27]!=0x84)throw new IOException("S7 test client accessed a non-DB area.");
            byte[] data;
            if(function==4) {
                byte[] bytes=await memory.ReadAsync(offset,count,ct);data=new byte[4+bytes.Length];
                data[0]=0xFF;data[1]=4;BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2),(ushort)(bytes.Length*8));bytes.CopyTo(data,4);
            } else if(function==5) {
                int payload=7+10+BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(13))+4;
                if(kind==1)await memory.WriteBitAsync(offset,bitAddress%8,request[payload]!=0,ct);
                else await memory.WriteAsync(offset,request.AsSpan(payload,count).ToArray(),ct);
                data=[0xFF];
            } else throw new IOException("Unexpected S7 test function.");
            await stream.WriteAsync(Reply(request,[function,1],data),ct);
        }
    }
    private static byte[] Reply(byte[] request,byte[] parameters,byte[] data) {
        var reply=new byte[7+12+parameters.Length+data.Length];reply[0]=3;
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2),(ushort)reply.Length);reply[4]=2;reply[5]=0xF0;reply[6]=0x80;
        reply[7]=0x32;reply[8]=3;reply[11]=request[11];reply[12]=request[12];
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(13),(ushort)parameters.Length);BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(15),(ushort)data.Length);
        parameters.CopyTo(reply,19);data.CopyTo(reply,19+parameters.Length);return reply;
    }
    private static async Task<byte[]> Packet(NetworkStream stream,CancellationToken ct) {
        byte[] header=new byte[4];await stream.ReadExactlyAsync(header,ct);int size=BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
        if(header[0]!=3||size<7||size>4096)throw new IOException("Invalid test TPKT.");
        byte[] packet=new byte[size];header.CopyTo(packet,0);await stream.ReadExactlyAsync(packet.AsMemory(4),ct);return packet;
    }
}
