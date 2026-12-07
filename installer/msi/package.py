"""Produce a WiX file table for the exact published Windows payload."""
from argparse import ArgumentParser
from pathlib import Path
import hashlib
import shutil
import uuid
import xml.etree.ElementTree as ET


NAMESPACE = "http://wixtoolset.org/schemas/v4/wxs"
ET.register_namespace("", NAMESPACE)
SCRIPTS = {".cmd", ".bat", ".ps1", ".psm1", ".vbs", ".js", ".wsf"}
COMPONENT_NAMESPACE = uuid.UUID("61de1555-e9f0-4105-af01-4e8d88ea39b8")


def element(parent, name, **attributes):
    return ET.SubElement(parent, f"{{{NAMESPACE}}}{name}", attributes)


def identifier(prefix, path):
    return prefix + hashlib.sha256(path.casefold().encode()).hexdigest()[:32]


def component(parent, identity, **attributes):
    return element(parent, "Component", Id=identifier("C", identity),
                   Guid=str(uuid.uuid5(COMPONENT_NAMESPACE, identity.casefold())), **attributes)


def make_fragment(payload, output):
    root = ET.Element(f"{{{NAMESPACE}}}Wix")
    fragment = element(root, "Fragment")
    group = element(fragment, "ComponentGroup", Id="ApplicationPayload")
    install = element(fragment, "DirectoryRef", Id="INSTALLFOLDER")
    fonts = element(fragment, "StandardDirectory", Id="FontsFolder")
    directories = {Path(): install}
    fonts_installed = set()

    for file in sorted(payload.rglob("*")):
        if not file.is_file() or file.suffix.lower() in SCRIPTS:
            continue
        rel = file.relative_to(payload)
        if rel.as_posix() == "SHA256SUMS.txt":
            continue
        if any(part.lower() == "localconfig" for part in rel.parts):
            raise ValueError(f"Unexpected live configuration in release: {rel}")

        for folder in reversed(rel.parents):
            if folder in directories:
                continue
            directory_id = "WinFormsFolder" if folder.as_posix() == "WinForms" else identifier("D", folder.as_posix())
            directories[folder] = element(directories[folder.parent], "Directory", Id=directory_id, Name=folder.name)

        options = {}
        if rel.as_posix() == "Service/appsettings.json":
            options = {"Permanent": "yes", "NeverOverwrite": "yes"}
        node = component(directories[rel.parent], rel.as_posix(), **options)
        file_id = "AppMainExe" if rel.as_posix() == "WinForms/PackLabelling.WinForms.exe" else identifier("F", rel.as_posix())
        element(node, "File", Id=file_id, Source=str(file), KeyPath="yes")
        element(group, "ComponentRef", Id=node.attrib["Id"])

        if rel.parts[0] == "Fonts" and file.suffix.lower() == ".ttf":
            if file.name.casefold() in fonts_installed:
                raise ValueError(f"Duplicate system font: {file.name}")
            fonts_installed.add(file.name.casefold())
            font_id = "system-font/" + file.name
            node = component(fonts, font_id, Permanent="yes", NeverOverwrite="yes")
            element(node, "File", Id=identifier("F", font_id), Source=str(file), KeyPath="yes", TrueType="yes")
            element(group, "ComponentRef", Id=node.attrib["Id"])

    if not fonts_installed:
        raise ValueError("No distributed label fonts in the Windows release")
    for required in ("Service/PackLabelling.Service.exe", "WinForms/PackLabelling.WinForms.exe", "build-info.json"):
        if not (payload / required).is_file():
            raise ValueError(f"Missing release payload file: {required}")
    ET.indent(root)
    ET.ElementTree(root).write(output, encoding="utf-8", xml_declaration=True)


if __name__ == "__main__":
    cli = ArgumentParser()
    cli.add_argument("payload", type=Path)
    cli.add_argument("output", type=Path)
    args = cli.parse_args()
    payload = args.payload.resolve()
    shutil.copyfile(Path(__file__).with_name("Установка MSI.md"), payload / "Установка MSI.md")
    make_fragment(payload, args.output)
