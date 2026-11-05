from pathlib import Path
import importlib.util
import json
import sys
import tempfile
import unittest

ROOT=Path(__file__).resolve().parents[1]
BASE=ROOT.parent/'labeller-s71200-v44'
sys.path.insert(0,str(BASE/'checks'))
from scl_scan import Scan

class Line(Scan):
    def __init__(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder)
            (root/'01_Types.scl').write_bytes((BASE/'01_Types.scl').read_bytes())
            (root/'02_FB_LABELLER.scl').write_bytes((ROOT/'FB_Line_S7.scl').read_bytes())
            super().__init__(root)
    def scan(self,elapsed=10):
        self.now+=elapsed
        for name,typ,value in self.temporary:self.variables[name]=self.initial(typ,value)
        self.execute(self.code)
        assert self.status.ReadRevision%2==0
        assert self.status.ReadRevision==self.diag.ReadRevision
        return self

def started():
    line=Line();line.set('ProgramRunning',True);line.set('FirstScan',True);line.scan()
    line.set('Current.Request',True);line.set('Current.RequestSequence',9);line.set('HMI_CMD.RequestSequence',9)
    line.set('FirstScan',False);line.scan();return line

class Checks(unittest.TestCase):
    def test_layout_has_fixed_word_alignment_and_expected_sizes(self):
        data=json.loads((ROOT/'s7-contract.json').read_text())
        self.assertEqual([(x['Name'],x['Offset'],x['Size']) for x in data['Structures']],
                         [('HMI_SET',28,42),('HMI_CMD',70,28),('HMI_STS',98,190),('HMI_DIAG',288,52)])
        self.assertEqual(data['TotalBytes'],340)
        cmd=data['Structures'][1]
        self.assertEqual([(f['Offset'],f['Bit']) for f in cmd['Fields'][-4:]],[(26,0),(26,1),(26,2),(26,3)])
    def test_applicator_logic_is_the_same_reviewed_fb(self):
        source=(ROOT/'Labeller_S7_V44_V45_V46.scl').read_text(encoding='utf-8-sig')
        fb=(BASE/'02_FB_LABELLER.scl').read_text(encoding='utf-8-sig').strip()
        self.assertIn(fb,source)
        self.assertIn('DATA_BLOCK "DB_LABELLER_S7"\n{ S7_Optimized_Access := \'FALSE\' }',source)
        self.assertNotIn('DATA_BLOCK "DB_LABELLER_OPC"',source)
    def test_line_run_heartbeat_and_common_publication(self):
        p=started();self.assertTrue(p.status.ProgramRunning);self.assertEqual(p.status.ContractVersion,3)
        self.assertEqual(p.diag.InterfaceVersion,3)
        revision=p.status.ReadRevision;p.scan();self.assertEqual(p.status.ReadRevision,revision)
        p.set('HeartbeatClock',True);p.scan();self.assertEqual(p.status.Heartbeat,1)
        p.set('Current.ProductCode','Артикул-123');p.set('Current.Request',True);p.set('Current.RequestSequence',9);p.scan()
        self.assertEqual(p.status.ProductCode,'Артикул-123');self.assertEqual(p.status.RequestSequence,9)
    def test_line_command_pulse_and_consecutive_duplicate(self):
        for code in [4,5,6]:
            p=started().command(code,job=9)
            self.assertTrue(p.get('CommandPulse'));self.assertEqual(p.get('Code'),code)
            p.scan();self.assertFalse(p.get('CommandPulse'))
            p.command(code,job=9);self.assertFalse(p.get('CommandPulse'))
    def test_line_odd_revision_bad_token_and_old_epoch_do_not_pulse(self):
        for kwargs in [{'revision':3},{'token':0},{'epoch':99}]:
            p=started().command(4,job=9,**kwargs);self.assertFalse(p.get('CommandPulse'))
    def test_stop_run_absorbs_the_old_command_and_changes_epoch(self):
        p=started().command(6,job=9);epoch=p.status.RunEpoch
        p.set('ProgramRunning',False);p.scan();self.assertFalse(p.status.ProgramRunning)
        p.set('FirstScan',True);p.set('ProgramRunning',True);p.scan()
        p.set('FirstScan',False);p.scan();self.assertFalse(p.get('CommandPulse'));self.assertNotEqual(p.status.RunEpoch,epoch)
    def test_line_epoch_exhaustion_cannot_wrap(self):
        p=started();p.set('EpochCounter',2**32-1);p.set('FirstScan',True);p.scan()
        p.set('FirstScan',False);p.scan();self.assertEqual(p.status.RunEpoch,2**32-1)
        self.assertFalse(p.status.ProgramRunning);self.assertTrue(p.diag.EpochExhausted)
    def test_stale_unit_and_commands_after_terminal_result_cannot_pulse(self):
        p=started().command(6,job=9).command(4,job=9)
        p.command(6,job=9);self.assertFalse(p.get('CommandPulse'))
        p.command(5,job=9);self.assertFalse(p.get('CommandPulse'))
        p=started().command(4,job=8);self.assertFalse(p.get('CommandPulse'));self.assertTrue(p.get('CommandRejected'))
        p=started();p.set('Current.Request',False);p.command(4,job=9);self.assertFalse(p.get('CommandPulse'))

if __name__=='__main__':unittest.main(verbosity=2)
