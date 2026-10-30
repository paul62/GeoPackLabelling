"""Regenerate the combined TIA external source and scalar OPC UA mapping.

This is packaging, not a Siemens compiler. Individual sources remain authoritative.
"""
from pathlib import Path
import csv
import io
import json
import re

ROOT = Path(__file__).resolve().parent


def members(source, name):
    body = re.search(r'TYPE "' + name + r'".*?STRUCT(.*?)END_STRUCT;', source, re.S).group(1)
    return re.findall(r'^\s*(\w+)\s*:\s*([\w]+(?:\[\d+\])?)', body, re.M)


def build():
    types = (ROOT / '01_Types.scl').read_text(encoding='utf-8-sig')
    fb = (ROOT / 'FB_LABELLER.scl.in').read_text(encoding='utf-8-sig')
    conditions = []
    for actual, next_name, typename in [('HMI_STS', 'NextStatus', 'UDT_LABELLER_HMI_STS'),
                                        ('HMI_DIAG', 'NextDiag', 'UDT_LABELLER_HMI_DIAG')]:
        conditions += [f'(#{actual}.{name} <> #{next_name}.{name})'
                       for name, _ in members(types, typename) if name != 'ReadRevision']
    conditions += ['((#HMI_STS.ReadRevision MOD UDINT#2) <> UDINT#0)']
    publication = '   #Changed :=\n      ' + ' OR\n      '.join(conditions) + ';\n'
    publication += '''   IF #Changed THEN
      #ReadBase := #HMI_STS.ReadRevision;
      IF (#ReadBase MOD UDINT#2) <> UDINT#0 THEN
         IF #ReadBase = UDINT#4294967295 THEN #ReadBase := UDINT#0;
         ELSE #ReadBase := #ReadBase + UDINT#1;
         END_IF;
      END_IF;
      #OddRevision := #ReadBase + UDINT#1;
      IF #OddRevision = UDINT#4294967295 THEN #EvenRevision := UDINT#0;
      ELSE #EvenRevision := #OddRevision + UDINT#1;
      END_IF;
      #HMI_STS.ReadRevision := #OddRevision;
      #HMI_DIAG.ReadRevision := #OddRevision;
      #NextStatus.ReadRevision := #OddRevision;
      #NextDiag.ReadRevision := #OddRevision;
      #HMI_STS := #NextStatus;
      #HMI_DIAG := #NextDiag;
      #HMI_DIAG.ReadRevision := #EvenRevision;
      #HMI_STS.ReadRevision := #EvenRevision;
   END_IF;
'''
    marker = '   // PUBLICATION_BODY is generated from the UDT member lists by build_package.py.'
    if marker not in fb:
        raise ValueError('Publication marker missing')
    fb = fb.replace(marker, publication.rstrip())
    fb = fb.replace('// Build template. Import 02_FB_LABELLER.scl or the combined source, not this file.\n', '')
    (ROOT / '02_FB_LABELLER.scl').write_text(fb, encoding='utf-8-sig')
    combined = types + '\n' + fb + '\n' + '\n'.join(
        (ROOT / name).read_text(encoding='utf-8-sig')
        for name in ['03_DataBlocks.scl', '04_CallExample.scl'])
    (ROOT / 'Labeller_S71200_V44.scl').write_text(combined, encoding='utf-8-sig')

    ua_types = {'Bool': 'Boolean', 'USInt': 'Byte', 'UInt': 'UInt16', 'UDInt': 'UInt32',
                'DInt': 'Int32', 'WString[64]': 'String'}
    command_fields = {'CommandRevision': 'CommandRevision', 'JobSequence': 'JobSequence',
                      'CommandCode': 'CommandCode', 'CommandRequestSequence': 'RequestSequence',
                      'CommandRunEpoch': 'RunEpoch', 'CommandContractToken': 'ContractToken'}
    status_fields = [name for name, _ in members(types, 'UDT_LABELLER_HMI_STS')][:24]
    nodes = {name: 'HMI_STS.' + name for name in status_fields}
    nodes.update({name: 'HMI_CMD.' + field for name, field in command_fields.items()})
    assert len(nodes) == 30

    rows = []
    for group in ['HMI_SET', 'HMI_CMD', 'HMI_STS', 'HMI_DIAG']:
        for name, scl_type in members(types, 'UDT_LABELLER_' + group):
            member = group + '.' + name
            client_key = next((key for key, value in nodes.items() if value == member), '')
            rows.append([f'"DB_LABELLER_OPC".{member}', scl_type, ua_types[scl_type],
                         'Read/Write' if group in ['HMI_SET', 'HMI_CMD'] else 'Read', client_key,
                         'REPLACE_WITH_ACTUAL_NAMESPACE_URI', 'REPLACE_WITH_ACTUAL_NODE_ID'])
    buffer = io.StringIO(newline='')
    writer = csv.writer(buffer, delimiter='\t', lineterminator='\n')
    writer.writerow(['PLC member', 'SCL type', 'OPC UA type', 'PC access', 'C# Nodes key',
                     'NamespaceUri', 'Identifier'])
    writer.writerows(rows)
    (ROOT / 'opcua-scalar-map.tsv').write_text(buffer.getvalue(), encoding='utf-8-sig')

    def address(member):
        # Intentionally NOT a guessed Siemens NodeId; fill it after browsing in UaExpert.
        return {'NamespaceUri': 'urn:REPLACE_WITH_ACTUAL_NAMESPACE_URI',
                'Identifier': 's=REPLACE_WITH_ACTUAL_NODE_ID_FOR_' + member.replace('.', '_')}

    config = {'Id': 'roll-app', 'Role': 'RollApplicator',
              'EndpointUrl': 'opc.tcp://REPLACE_WITH_PLC_IP:4840', 'Authentication': 'UserName',
              'UserEnvironment': 'PACKLABELLING_UA_USER', 'PasswordEnvironment': 'PACKLABELLING_UA_PASSWORD',
              'PollMs': 200, 'IoTimeoutMs': 3000, 'ConnectTimeoutMs': 15000,
              'SnapshotAttempts': 3, 'HeartbeatTimeoutMs': 3000, 'SequenceEpoch': 'commissioning-1',
              'NumberFormat': 'D6', 'Nodes': {key: address(value) for key, value in nodes.items()},
              'ServiceIo': {'ServiceModeNode': address('HMI_STS.ServiceModeActive'),
                            'Inputs': [], 'Outputs': []}}
    for title, field in [('Дома', 'HomePosition'), ('Этикетка', 'LabelPresent'),
                         ('Подушка', 'PadContact'), ('Нижнее положение', 'LowerPosition')]:
        config['ServiceIo']['Inputs'].append({'Name': title, 'Node': address('HMI_STS.' + field)})
    for title, field in [('Поддув', 'Blow'), ('Вакуум', 'Vacuum'), ('Вперёд', 'Forward'), ('Назад', 'Back')]:
        config['ServiceIo']['Outputs'].append({'Name': title,
            'ReadbackNode': address('HMI_STS.' + field + 'Active'),
            'CommandNode': address('HMI_CMD.Manual' + field)})
    (ROOT / 'applicator-plc.example.json').write_text(
        json.dumps(config, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print('Generated combined SCL, scalar tag map, C# v3 configuration fragment.')


if __name__ == '__main__':
    build()
