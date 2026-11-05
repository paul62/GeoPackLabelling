"""Generate one SCL implementation and two engineering profiles for FW4.5/4.6.

The machine logic comes from the reviewed v4.4 source. Firmware support for
OPC UA structures is an engineering/server capability, not another motion algorithm.
"""
from pathlib import Path
import csv
import hashlib
import importlib.util
import io
import json
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parent
BASE = ROOT.parent / 'labeller-s71200-v44'
URI = 'urn:packlabelling:labeller:udt:1'
MODEL_VERSION = '1.0.0'
NS = 'http://opcfoundation.org/UA/2011/03/UANodeSet.xsd'
TYPES = {'Bool': ('Boolean', 1), 'USInt': ('Byte', 3), 'UInt': ('UInt16', 5),
         'DInt': ('Int32', 6), 'UDInt': ('UInt32', 7), 'WString[64]': ('String', 12)}
ET.register_namespace('', NS)


def element(parent, tag, text=None, **attributes):
    node = ET.SubElement(parent, '{' + NS + '}' + tag, {key: str(value) for key, value in attributes.items()})
    if text is not None:
        node.text = str(text)
    return node


def reference(parent, target, kind, inverse=False):
    attributes = {'ReferenceType': kind}
    if inverse:
        attributes['IsForward'] = 'false'
    element(parent, 'Reference', target, **attributes)


def build():
    spec = importlib.util.spec_from_file_location('labeller_v44_builder', BASE / 'build_package.py')
    base_builder = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(base_builder)
    source = (BASE / 'Labeller_S71200_V44.scl').read_text(encoding='utf-8-sig')
    source = source.replace('// PackLabelling: S7-1200 FW V4.4, TIA Portal V16 or later.\n'
                            '// OPC UA V4.4: expose scalar members, NOT a whole UDT value.\n',
                            '// PackLabelling: S7-1200 FW V4.5 / V4.6.\n'
                            '// FW4.5: TIA V17+. FW4.6: TIA V18+. Same control logic.\n'
                            '// OPC UA: map whole UDT variables AND scalar revision members in TIA.\n')
    (ROOT / 'Labeller_S71200_V45_V46.scl').write_text(source, encoding='utf-8-sig')
    (ROOT / 'applicator-plc.scalar-v3.example.json').write_bytes((BASE / 'applicator-plc.example.json').read_bytes())
    (ROOT / 'opcua-scalar-map.tsv').write_bytes((BASE / 'opcua-scalar-map.tsv').read_bytes())
    scalar_config=json.loads((ROOT / 'applicator-plc.scalar-v3.example.json').read_text())
    structured_config={key:value for key,value in scalar_config.items() if key!='Nodes'}
    structured_config['ExchangeMode']='StructuredUdt'
    root_members={'HmiSet':'HMI_SET','HmiCmd':'HMI_CMD','HmiSts':'HMI_STS','HmiDiag':'HMI_DIAG',
                  'SetRevision':'HMI_SET.SetRevision','CommandRevision':'HMI_CMD.CommandRevision',
                  'StatusReadRevision':'HMI_STS.ReadRevision','DiagReadRevision':'HMI_DIAG.ReadRevision'}
    structured_config['StructuredNodes']={key:{'NamespaceUri':URI,'Identifier':'s=REPLACE_WITH_ACTUAL_NODE_ID_FOR_'+member.replace('.','_')}
                                         for key,member in root_members.items()}
    (ROOT / 'applicator-plc.structured-v3.example.json').write_text(json.dumps(structured_config,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    cycle = ('# Подключение и цикл · общий FB\n\n'
             'Это справочник общего автомата из комплекта V4.4: входы/выходы, Retain, '
             'параметры, аварии и стендовые проверки применимы также к V4.5/V4.6. '
             '**Имя импортируемого файла, версию TIA и настройку структур OPC UA берите '
             'из README.md текущего комплекта.**\n\n')
    cycle += (BASE / 'README.md').read_text(encoding='utf-8')
    (ROOT / 'CYCLE-AND-WIRING.md').write_text(cycle, encoding='utf-8')

    types_source = (BASE / '01_Types.scl').read_text(encoding='utf-8-sig')
    model = ET.Element('{' + NS + '}UANodeSet', {'LastModified': '2026-10-30T00:00:00Z'})
    namespaces = element(model, 'NamespaceUris')
    element(namespaces, 'Uri', URI)
    models = element(model, 'Models')
    own_model = element(models, 'Model', ModelUri=URI, Version=MODEL_VERSION,
                        PublicationDate='2026-10-30T00:00:00Z')
    # Do not bind TIA V17/V18 to a guessed/future Core NodeSet release.
    element(own_model, 'RequiredModel', ModelUri='http://opcfoundation.org/UA/')
    folder = element(model, 'UAObject', NodeId='ns=1;i=5000', BrowseName='1:Labeller')
    element(folder, 'DisplayName', 'Labeller')
    refs = element(folder, 'References')
    reference(refs, 'i=85', 'i=35', True)  # ObjectsFolder / Organizes
    reference(refs, 'i=61', 'i=40')       # FolderType / HasTypeDefinition

    structures = []
    rows = []
    for index, group in enumerate(['HMI_SET', 'HMI_CMD', 'HMI_STS', 'HMI_DIAG']):
        type_name = 'UDT_LABELLER_' + group
        fields = base_builder.members(types_source, type_name)
        datatype_id, encoding_id, variable_id = 1001 + index, 1501 + index, 2001 + index
        datatype = element(model, 'UADataType', NodeId=f'ns=1;i={datatype_id}', BrowseName='1:' + type_name)
        element(datatype, 'DisplayName', type_name)
        refs = element(datatype, 'References')
        reference(refs, 'i=22', 'i=45', True)  # Structure / HasSubtype
        reference(refs, f'ns=1;i={encoding_id}', 'i=38')
        definition = element(datatype, 'Definition', Name='1:' + type_name)
        for field, scl_type in fields:
            element(definition, 'Field', Name=field, DataType='i=' + str(TYPES[scl_type][1]))

        encoding = element(model, 'UAObject', NodeId=f'ns=1;i={encoding_id}', BrowseName='0:Default Binary')
        element(encoding, 'DisplayName', 'Default Binary')
        refs = element(encoding, 'References')
        reference(refs, f'ns=1;i={datatype_id}', 'i=38', True)
        reference(refs, 'i=76', 'i=40')  # DataTypeEncodingType

        access = 3 if group in ['HMI_SET', 'HMI_CMD'] else 1
        variable = element(model, 'UAVariable', NodeId=f'ns=1;i={variable_id}', BrowseName='1:' + group,
                           DataType=f'ns=1;i={datatype_id}', ValueRank=-1, AccessLevel=access, UserAccessLevel=access,
                           ParentNodeId='ns=1;i=5000')
        element(variable, 'DisplayName', group)
        refs = element(variable, 'References')
        reference(refs, 'ns=1;i=5000', 'i=35', True)
        reference(refs, 'i=63', 'i=40')  # BaseDataVariableType
        reference(folder.find('{' + NS + '}References'), f'ns=1;i={variable_id}', 'i=35')
        for field_index, (field, scl_type) in enumerate(fields):
            field_id = 10000 + index * 100 + field_index
            child = element(model, 'UAVariable', NodeId=f'ns=1;i={field_id}', BrowseName='1:' + field,
                            DataType='i=' + str(TYPES[scl_type][1]), ValueRank=-1,
                            AccessLevel=access, UserAccessLevel=access, ParentNodeId=f'ns=1;i={variable_id}')
            element(child, 'DisplayName', field)
            child_refs = element(child, 'References')
            reference(child_refs, f'ns=1;i={variable_id}', 'i=47', True)  # HasComponent
            reference(child_refs, 'i=63', 'i=40')
            reference(refs, f'ns=1;i={field_id}', 'i=47')
            rows.append([group, type_name, field_index, field, scl_type, TYPES[scl_type][0],
                         f'ns=1;i={field_id}', f'"DB_LABELLER_OPC".{group}.{field}'])
        structures.append({'Name': group, 'PlcType': type_name,
                           'PlcVariable': f'"DB_LABELLER_OPC".{group}',
                           'ModelDataTypeId': f'ns=1;i={datatype_id}',
                           'ModelBinaryEncodingId': f'ns=1;i={encoding_id}',
                           'ModelVariableId': f'ns=1;i={variable_id}',
                           'Access': 'ReadWrite' if access == 3 else 'ReadOnly',
                           'Fields': [{'Name': field, 'SclType': scl_type, 'UaType': TYPES[scl_type][0]}
                                      for field, scl_type in fields]})
    ET.indent(model, space='  ')
    ET.ElementTree(model).write(ROOT / 'PackLabelling.Labeller.NodeSet2.xml', encoding='utf-8', xml_declaration=True)
    schema = {'SchemaKind': 'LabellerEngineeringContract', 'Version': MODEL_VERSION,
              'NamespaceUri': URI, 'Structures': structures,
              'RuntimeNodeIdsMustBeBrowsed': True, 'CurrentCSharpClient': 'scalar-v3 or structured-udt-v3',
              'StructuredClientImplemented': True,
              'CommandCommit': 'odd scalar revision -> full UDT with ODD revision -> even scalar revision',
              'SettingsCommit': 'odd scalar revision -> full UDT with ODD revision -> even scalar revision'}
    (ROOT / 'udt-contract.json').write_text(json.dumps(schema, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    table = io.StringIO(newline='')
    writer = csv.writer(table, delimiter='\t', lineterminator='\n')
    writer.writerow(['UDT node', 'PLC type', 'Binary field order (zero based)', 'Field', 'SCL type',
                     'UA type', 'MODEL leaf NodeId (NOT a verified runtime ID)', 'PLC member'])
    writer.writerows(rows)
    (ROOT / 'opcua-structured-map.tsv').write_text(table.getvalue(), encoding='utf-8-sig')
    digest = hashlib.sha256((ROOT / 'Labeller_S71200_V45_V46.scl').read_bytes()).hexdigest()
    for firmware, tia in [('4.5', 17), ('4.6', 18)]:
        profile = {'ProfileKind': 'TIA engineering profile; NOT appsettings', 'CpuFamily': 'S7-1200 classic',
                   'Firmware': firmware, 'MinimumTiaPortal': tia, 'SclSource': '../Labeller_S71200_V45_V46.scl',
                   'SclSha256': digest, 'ControlLogic': 'same for FW4.5 and FW4.6',
                   'NodeSet': '../PackLabelling.Labeller.NodeSet2.xml', 'NamespaceUri': URI,
                   'OpcUaPort': 4840, 'SecurityPolicy': 'Basic256Sha256', 'SecurityMode': 'SignAndEncrypt',
                   'Authentication': 'UserName', 'RuntimeLicense': 'SIMATIC OPC UA S7-1200 Basic',
                   'LegacyClientConfiguration': '../applicator-plc.scalar-v3.example.json',
                   'StructuredClientConfiguration': '../applicator-plc.structured-v3.example.json',
                   'TiaCompiled': False, 'HardwareTested': False, 'NodeSetTiaImported': False}
        profiles = ROOT / 'profiles'
        profiles.mkdir(exist_ok=True)
        (profiles / ('fw' + firmware.replace('.', '') + '.json')).write_text(
            json.dumps(profile, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print('Generated common FW4.5/FW4.6 SCL, two profiles, four structured OPC UA types and scalar compatibility map.')


if __name__ == '__main__':
    build()
