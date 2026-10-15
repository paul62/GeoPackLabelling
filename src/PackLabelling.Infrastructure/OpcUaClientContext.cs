using System.Net;
using System.Security.Cryptography.X509Certificates;
using Opc.Ua;
using Opc.Ua.Configuration;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class OpcUaClientContext {
    public ApplicationConfiguration Configuration { get; }
    public ITelemetryContext Telemetry { get; }
    public string PublicCertificatePath { get; }

    private OpcUaClientContext(ApplicationConfiguration configuration,ITelemetryContext telemetry,string certificatePath) {
        Configuration=configuration;Telemetry=telemetry;PublicCertificatePath=certificatePath;
    }

    // Run once before starting the workers: they share the application identity, never a session.
    public static async Task<OpcUaClientContext> CreateAsync(OpcUaClientOptions options,CancellationToken ct) {
        options.Validate();
        string pki=Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.PkiDirectory));
        foreach(string store in new[]{"own","trusted","issuer","rejected"})Directory.CreateDirectory(Path.Combine(pki,store,"certs"));
        var telemetry=DefaultTelemetry.Create(_=>{});
        var certificate=new CertificateIdentifier {
            StoreType="Directory",StorePath=Path.Combine(pki,"own"),
            SubjectName="CN=PackLabelling OPC UA Client",
            CertificateType=ObjectTypeIds.RsaSha256ApplicationCertificateType
        };
        var config=new ApplicationConfiguration(telemetry) {
            ApplicationName="PackLabelling.Equipment",
            ApplicationUri=options.ApplicationUri.Length==0?$"urn:{Dns.GetHostName()}:PackLabelling:Equipment":options.ApplicationUri,
            ApplicationType=ApplicationType.Client,
            SecurityConfiguration=new SecurityConfiguration {
                ApplicationCertificates=new CertificateIdentifierCollection{certificate},
                TrustedPeerCertificates=new CertificateTrustList{StoreType="Directory",StorePath=Path.Combine(pki,"trusted")},
                TrustedIssuerCertificates=new CertificateTrustList{StoreType="Directory",StorePath=Path.Combine(pki,"issuer")},
                RejectedCertificateStore=new CertificateStoreIdentifier{StoreType="Directory",StorePath=Path.Combine(pki,"rejected")},
                AutoAcceptUntrustedCertificates=false,AddAppCertToTrustedStore=false,
                RejectSHA1SignedCertificates=true,RejectUnknownRevocationStatus=true,MinimumCertificateKeySize=2048
            },
            TransportQuotas=new TransportQuotas{OperationTimeout=15000,MaxMessageSize=1024*1024,MaxByteStringLength=1024*1024},
            ClientConfiguration=new ClientConfiguration{DefaultSessionTimeout=options.SessionTimeoutMs}
        };
        await config.ValidateAsync(ApplicationType.Client,ct);
        var application=new ApplicationInstance(config,telemetry);
        if(!await application.CheckApplicationInstanceCertificatesAsync(silent:true,ct:ct))
            throw new InvalidOperationException("OPC UA client certificate is missing or invalid.");
        var publicCertificate=await certificate.FindAsync(false,config.ApplicationUri,telemetry,ct)
            ??throw new InvalidOperationException("OPC UA client certificate was not created.");
        string certificatePath=Path.Combine(pki,"client-certificate.der");
        await File.WriteAllBytesAsync(certificatePath,publicCertificate.Export(X509ContentType.Cert),ct);
        return new(config,telemetry,certificatePath);
    }
}
