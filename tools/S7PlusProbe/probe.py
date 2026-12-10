"""Read-only S7CommPlus diagnostics for PackLabelling."""

import argparse
from contextlib import suppress
from datetime import datetime, timezone
from getpass import getpass
from ipaddress import ip_address
import json
from pathlib import Path
import re
import struct
import sys

from cryptography import x509
from cryptography.hazmat.primitives import hashes
from s7commplus import Client, S7Error


def fingerprint(text):
    cleaned = re.sub(r"[:\s-]", "", text)
    if not re.fullmatch(r"[a-fA-F0-9]{64}", cleaned):
        raise argparse.ArgumentTypeError("Use the 64 hexadecimal digits of the PLC certificate's SHA-256.")
    return cleaned.lower()


def certificate_pin(path):
    data = path.read_bytes()
    certificate = (x509.load_pem_x509_certificate(data) if b"-----BEGIN CERTIFICATE-----" in data
                   else x509.load_der_x509_certificate(data))
    return certificate.fingerprint(hashes.SHA256()).hex()


def emit(**data):
    print(json.dumps({"pcReadUtc": datetime.now(timezone.utc).isoformat(), **data},
                     default=json_value, allow_nan=False), flush=True)


def json_value(value):
    if isinstance(value, bytes):
        return value.hex()
    if isinstance(value, datetime):
        return value.isoformat()
    return str(value)


def inspect(client, args):
    if args.header_db is not None:
        contract_path = Path(__file__).with_name("s7-contract.json")
        if not getattr(sys, "frozen", False):
            contract_path = Path(__file__).resolve().parents[2] / "plc/labeller-s7/s7-contract.json"
        contract = json.loads(contract_path.read_text(encoding="utf-8"))
        raw = client.db_read(args.header_db, 0, contract["HeaderBytes"])
        if len(raw) != contract["HeaderBytes"]:
            raise ValueError(f"DB{args.header_db} returned an incomplete contract header.")
        fields = struct.unpack(">7I", raw)
        expected = (contract["Magic"], contract["Version"], contract["LayoutCrc"],
                    *(item["Size"] for item in contract["Structures"]))
        emit(db=args.header_db, headerHex=raw.hex(), contractMatches=fields == expected)
        return 0 if fields == expected else 2

    values = client.read_values(args.tag)
    emit(values=dict(zip(args.tag, values, strict=True)))
    if args.samples == 0:
        return 0

    catalog = client.refresh_tag_catalog()
    tags = [catalog.resolve(name) for name in args.tag]
    watch = client.create_subscription(tags, cycle_ms=100)
    try:
        for _ in range(args.samples):
            event = client.receive_subscription_notification(watch, timeout=args.timeout)
            source_time = event.timestamp_microseconds
            emit(plcNotificationTimestampMicroseconds=source_time, sequence=event.sequence_number,
                 values={name: event.decoded_values.get(index, event.values.get(index))
                         for index, name in enumerate(args.tag, 1) if index in event.values},
                 itemErrors=event.errors)
            if event.errors:
                return 2
        return 0
    finally:
        with suppress(S7Error, OSError):
            client.delete_subscription(watch)


def main(argv=None):
    parser = argparse.ArgumentParser(description="PackLabelling S7+ TLS diagnostics. Reads PLC variables only.")
    parser.add_argument("--host", type=ip_address, required=True, help="PLC IP address")
    parser.add_argument("--port", type=int, default=102)
    trust = parser.add_mutually_exclusive_group(required=True)
    trust.add_argument("--cert", type=Path, help="Trusted public PLC certificate exported from TIA, DER or PEM")
    trust.add_argument("--fingerprint", type=fingerprint, help="Trusted PLC certificate SHA-256")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--header-db", type=int, help="Read the 28-byte header of a standard PackLabelling DB")
    mode.add_argument("--tag", action="append", help="Symbolic tag name, repeat this argument for each tag")
    parser.add_argument("--samples", type=int, default=0, help="Number of data-change notifications to receive")
    parser.add_argument("--timeout", type=int, default=10, help="Timeout in seconds for each notification or request")
    parser.add_argument("--ask-password", action="store_true", help="Ask for the PLC password through the console")
    args = parser.parse_args(argv)
    if not 1 <= args.port <= 65535 or not 1 <= args.timeout <= 60 or not 0 <= args.samples <= 100:
        parser.error("Port must be 1–65535, timeout 1–60 seconds and samples 0–100.")
    if (args.header_db is not None and not 1 <= args.header_db <= 65535
            or args.samples and args.tag is None):
        parser.error("Use --header-db 1–65535 or use --samples with --tag.")

    try:
        pin = args.fingerprint or certificate_pin(args.cert)
        password = getpass("PLC password: ") if args.ask_password else None
        with Client() as client:
            client.connect(str(args.host), port=args.port, use_tls=True, tls_cert_fingerprint=pin,
                           password=password, timeout=args.timeout, auto_reconnect=False,
                           allow_legacy_key_fallback=False)
            return inspect(client, args)
    except (OSError, S7Error, ValueError, KeyError) as error:
        print(f"S7+ failed: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
