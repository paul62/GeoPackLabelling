from pathlib import Path
import hashlib
import importlib.util
import json
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
BASE = ROOT.parent / 'labeller-s71200-v44'
NS = {'ua': 'http://opcfoundation.org/UA/2011/03/UANodeSet.xsd'}


class ProfilesChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tree = ET.parse(ROOT / 'PackLabelling.Labeller.NodeSet2.xml')
        cls.contract = json.loads((ROOT / 'udt-contract.json').read_text())
        cls.nodes = {node.attrib['NodeId']: node for node in cls.tree.getroot() if 'NodeId' in node.attrib}

    def test_common_scl_machine_code_is_unchanged(self):
        original = (BASE / 'Labeller_S71200_V44.scl').read_text(encoding='utf-8-sig')
        current = (ROOT / 'Labeller_S71200_V45_V46.scl').read_text(encoding='utf-8-sig')
        self.assertEqual(original[original.index('TYPE '):], current[current.index('TYPE '):])

    def test_profiles_differ_only_in_engineering_versions(self):
        profiles = [json.loads((ROOT / 'profiles' / name).read_text()) for name in ['fw45.json', 'fw46.json']]
        self.assertEqual([x['MinimumTiaPortal'] for x in profiles], [17, 18])
        self.assertEqual([x['Firmware'] for x in profiles], ['4.5', '4.6'])
        digest = hashlib.sha256((ROOT / 'Labeller_S71200_V45_V46.scl').read_bytes()).hexdigest()
        for profile in profiles:
            self.assertEqual(profile['SclSha256'], digest)
            self.assertFalse(profile['TiaCompiled'])
        for key in ['Firmware', 'MinimumTiaPortal']:
            for profile in profiles:
                del profile[key]
        self.assertEqual(*profiles)

    def test_four_structures_match_all_plc_fields_and_order(self):
        spec = importlib.util.spec_from_file_location('v44_builder', BASE / 'build_package.py')
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)
        types = (BASE / '01_Types.scl').read_text(encoding='utf-8-sig')
        self.assertEqual(len(self.contract['Structures']), 4)
        scalar_types = {'Bool': 'i=1', 'USInt': 'i=3', 'UInt': 'i=5', 'DInt': 'i=6',
                        'UDInt': 'i=7', 'WString[64]': 'i=12'}
        for structure in self.contract['Structures']:
            datatype = self.nodes[structure['ModelDataTypeId']]
            definition = datatype.find('ua:Definition', NS)
            fields = builder.members(types, structure['PlcType'])
            self.assertEqual([node.attrib['Name'] for node in definition], [name for name, _ in fields])
            self.assertEqual([(x['Name'], x['SclType']) for x in structure['Fields']], fields)
            self.assertEqual([node.attrib['DataType'] for node in definition],
                             [scalar_types[typ] for _, typ in fields])

    def test_unique_ids_and_no_dangling_custom_references(self):
        ids = [node.attrib['NodeId'] for node in self.tree.getroot() if 'NodeId' in node.attrib]
        self.assertEqual(len(ids), len(set(ids)))
        for node in self.tree.iter():
            if node.tag.endswith('Reference') and node.text.startswith('ns=1;'):
                self.assertIn(node.text, self.nodes)
            for key in ['DataType', 'ParentNodeId']:
                if node.attrib.get(key, '').startswith('ns=1;'):
                    self.assertIn(node.attrib[key], self.nodes)

    def test_root_variables_are_structured_and_read_only_status(self):
        for structure in self.contract['Structures']:
            node = self.nodes[structure['ModelVariableId']]
            self.assertEqual(node.attrib['DataType'], structure['ModelDataTypeId'])
            access = '3' if structure['Name'] in ['HMI_SET', 'HMI_CMD'] else '1'
            self.assertEqual(node.attrib['AccessLevel'], access)
            self.assertEqual(node.attrib['UserAccessLevel'], access)
            for reference in node.find('ua:References', NS):
                if reference.attrib['ReferenceType'] == 'i=47':
                    self.assertEqual(self.nodes[reference.text].attrib['AccessLevel'], access)

    def test_scalar_revision_leaves_exist_for_safe_commit_and_snapshot(self):
        required = {'HMI_CMD': 'CommandRevision', 'HMI_SET': 'SetRevision',
                    'HMI_STS': 'ReadRevision', 'HMI_DIAG': 'ReadRevision'}
        for structure in self.contract['Structures']:
            root = self.nodes[structure['ModelVariableId']]
            children = [self.nodes[ref.text] for ref in root.find('ua:References', NS)
                        if ref.attrib['ReferenceType'] == 'i=47']
            leaf = next(node for node in children if node.attrib['BrowseName'] == '1:' + required[structure['Name']])
            self.assertEqual(leaf.attrib['DataType'], 'i=7')
        self.assertIn('ODD revision', self.contract['CommandCommit'])
        self.assertTrue(self.contract['StructuredClientImplemented'])

    def test_binary_encoding_links_match_datatypes(self):
        for structure in self.contract['Structures']:
            refs = self.nodes[structure['ModelDataTypeId']].find('ua:References', NS)
            self.assertTrue(any(ref.attrib['ReferenceType'] == 'i=38' and
                                ref.text == structure['ModelBinaryEncodingId'] for ref in refs))
            encoding = self.nodes[structure['ModelBinaryEncodingId']]
            self.assertEqual(encoding.attrib['BrowseName'], '0:Default Binary')

    def test_existing_csharp_scalar_configuration_remains_identical(self):
        expected = json.loads((BASE / 'applicator-plc.example.json').read_text())
        actual = json.loads((ROOT / 'applicator-plc.scalar-v3.example.json').read_text())
        self.assertEqual(actual, expected)
        self.assertEqual(len(actual['Nodes']), 30)

    def test_structured_client_uses_four_roots_and_four_revision_aliases(self):
        config=json.loads((ROOT / 'applicator-plc.structured-v3.example.json').read_text())
        self.assertEqual(config['ExchangeMode'],'StructuredUdt')
        self.assertNotIn('Nodes',config)
        self.assertEqual(set(config['StructuredNodes']),{'HmiSet','HmiCmd','HmiSts','HmiDiag','SetRevision','CommandRevision','StatusReadRevision','DiagReadRevision'})
        self.assertTrue(all('REPLACE' in x['Identifier'] for x in config['StructuredNodes'].values()))


if __name__ == '__main__':
    unittest.main(verbosity=2)
