"""Verify the shipped probe against a loopback S7CommPlus TLS emulator."""

from datetime import datetime, timedelta, timezone
import json
from pathlib import Path
import struct
import subprocess
import sys
from tempfile import TemporaryDirectory

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import rsa
from s7commplus import Server
from s7commplus.protocol import ProtocolVersion


def main(executable):
    with TemporaryDirectory() as temp:
        root = Path(temp)
        contract = json.loads(Path("plc/labeller-s7/s7-contract.json").read_text(encoding="utf-8"))
        header = struct.pack(">7I", contract["Magic"], contract["Version"], contract["LayoutCrc"],
                             *(item["Size"] for item in contract["Structures"]))
        key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        name = x509.Name([x509.NameAttribute(x509.NameOID.COMMON_NAME, "Loopback test only")])
        now = datetime.now(timezone.utc)
        certificate = (x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key())
                       .serial_number(x509.random_serial_number()).not_valid_before(now - timedelta(minutes=5))
                       .not_valid_after(now + timedelta(minutes=5)).sign(key, hashes.SHA256()))
        cert = root / "plc.cer"
        cert.write_bytes(certificate.public_bytes(serialization.Encoding.DER))
        cert_pem = root / "plc.pem"
        cert_pem.write_bytes(certificate.public_bytes(serialization.Encoding.PEM))
        key_pem = root / "key.pem"
        key_pem.write_bytes(key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8,
                                             serialization.NoEncryption()))
        with Server(protocol_version=ProtocolVersion.V2) as server:
            db = server.register_raw_db(100, bytearray(header))
            server.start(host="127.0.0.1", port=0, use_tls=True, tls_cert=str(cert_pem), tls_key=str(key_pem))
            command = [*executable, "--host", "127.0.0.1", "--port", str(server.port), "--header-db", "100"]
            result = subprocess.run([*command, "--cert", str(cert)], capture_output=True, text=True, timeout=20)
            if result.returncode != 0 or not json.loads(result.stdout)["contractMatches"]:
                raise RuntimeError(f"Trusted certificate read failed: {result.stdout} {result.stderr}")
            wrong_pin = subprocess.run([*command, "--fingerprint", "0" * 64],
                                       capture_output=True, text=True, timeout=20)
            if wrong_pin.returncode != 1 or wrong_pin.stdout or "certificate" not in wrong_pin.stderr.lower():
                raise RuntimeError(f"Wrong certificate was not rejected: {wrong_pin.stdout} {wrong_pin.stderr}")
            if db.data != header:
                raise RuntimeError("The diagnostic changed the PLC DB.")
            print("PASS: verified S7+ TLS, read the header, rejected an incorrect certificate and left the DB unchanged.")


if __name__ == "__main__":
    main(sys.argv[1:])
