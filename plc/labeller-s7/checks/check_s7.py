from pathlib import Path
import importlib.util
import json
import sys
import unittest

ROOT=Path(__file__).resolve().parents[1]
BASE=ROOT/'source'
sys.path.insert(0,str(ROOT/'checks'))
from scl_scan import Scan

LINE_FILES = (
    ROOT/'winder/FB_WinderExchange.scl',
    ROOT/'palletizer/FB_PalletizerExchange.scl',
)


class Line(Scan):
    def __init__(self, source=LINE_FILES[0]):
        super().__init__(source=source.read_text(encoding='utf-8-sig'))
        self.wire_writes=[]

    def set(self,path,value):
        if path.startswith(('HMI_STS','HMI_DIAG')):
            self.wire_writes.append((path,self.status.ReadRevision,self.diag.ReadRevision))
        super().set(path,value)

    def scan(self,elapsed=10):
        self.now+=elapsed
        self.advance_pc()
        for name,typ,value in self.temporary:self.variables[name]=self.initial(typ,value)
        self.execute(self.code)
        return self


def assign(line, number):
    line.set('HMI_CMD.RequestSequence',line.status.ActiveJobSequence)
    line.command(7,job=number)
    line.set('HMI_CMD.RequestSequence',number)
    return line


def started(source=LINE_FILES[0]):
    line=Line(source);line.set('FirstScan',True);line.scan()
    line.set('FirstScan',False)
    line.publish_pc().scan();line.publish_pc().scan()
    if source==LINE_FILES[0]:
        line.command(7,job=100)
    line.set('LINE_IN.UnitNumber',17)
    line.set('LINE_IN.Request',True);line.set('LINE_IN.RequestSequence',9);line.set('HMI_CMD.RequestSequence',9)
    line.scan()
    if source==LINE_FILES[0]:assign(line,9)
    line.pc_at=line.now
    line.pc_auto=True
    return line

class Checks(unittest.TestCase):
    def test_each_line_commits_directly_to_the_standard_db(self):
        for source in LINE_FILES:
            with self.subTest(source=source.name):
                p=Line(source)
                self.assertIn("{ S7_Optimized_Access := 'FALSE' }",p.source)
                self.assertEqual(p.source.count('\nFUNCTION_BLOCK '),1)
                self.assertNotIn('\nFUNCTION ',p.source)
                self.assertNotIn('DATA_BLOCK ',p.source)
                p.set('HMI_STS.ReadRevision',2**32-2)
                p.set('HMI_DIAG.ReadRevision',2**32-2)
                p.set('HMI_STS.RunEpoch',7)
                p.led_status.update({1:2,2:4})
                p.wire_writes.clear()
                p.scan()
                odd=2**32-1
                self.assertEqual(p.wire_writes[:3],[
                    ('HMI_STS.ReadRevision',odd-1,odd-1),
                    ('HMI_DIAG.ReadRevision',odd,odd-1),
                    ('HMI_STS',odd,odd)])
                self.assertTrue(all((r,d)==(odd,odd) for _,r,d in p.wire_writes[3:-1]))
                self.assertEqual(p.wire_writes[-1],('HMI_STS.ReadRevision',odd,0))
                self.assertEqual(p.status.ReadRevision,0)
                self.assertEqual(p.diag.ReadRevision,0)
                self.assertEqual(p.status.RunEpoch,8)
                self.assertTrue(p.diag.CpuRunActive)
                self.assertTrue(p.diag.CpuErrorActive)
                p.scan()
                p.wire_writes.clear()
                p.scan()
                self.assertFalse(p.wire_writes)
                p.set('HMI_DIAG.ReadRevision',p.status.ReadRevision+1)
                p.scan()
                self.assertEqual(p.status.ReadRevision,p.diag.ReadRevision)
                self.assertEqual(p.status.ReadRevision%2,0)

    def test_line_reinitialized_in_run_echoes_new_challenges_and_discards_old_command(self):
        p=Line()
        p.set('HMI_STS.RunEpoch',14)
        p.set('LINE_IN.Request',True)
        p.set('LINE_IN.RequestSequence',8)
        p.set('HMI_CMD.RequestSequence',8)
        p.set('HMI_CMD.CommandRevision',2)
        p.set('HMI_CMD.ContractToken',2 ^ 0x504C0004)
        p.set('HMI_CMD.CommandCode',4)
        p.set('HMI_CMD.RunEpoch',14)
        p.scan()
        self.assertEqual(p.status.RunEpoch,15)
        self.assertFalse(p.status.ProgramRunning)
        p.publish_pc().scan()
        p.publish_pc().scan()
        self.assertTrue(p.status.ProgramRunning)
        self.assertTrue(p.get('PcConnected'))
        self.assertEqual(p.status.Heartbeat,p.get('HMI_CMD.PcHeartbeat'))
        self.assertFalse(p.get('CommandPulse'))
    def test_layout_has_fixed_word_alignment_and_expected_sizes(self):
        data=json.loads((ROOT/'s7-contract.json').read_text())
        self.assertEqual([(x['Name'],x['Offset'],x['Size']) for x in data['Structures']],
                         [('HMI_SET',28,42),('HMI_CMD',70,38),('HMI_STS',108,190),('HMI_DIAG',298,54)])
        self.assertEqual(data['TotalBytes'],352)
        self.assertEqual(data['Version'],2)
        cmd=data['Structures'][1]
        self.assertEqual([(f['Offset'],f['Bit']) for f in cmd['Fields'] if f['Name'].startswith('Manual')],[(26,0),(26,1),(26,2),(26,3)])
    def test_line_ready_depends_on_link_and_line_fault(self):
        p=started()
        self.assertFalse(p.get('LINE_IN.Ready'))
        self.assertTrue(p.status.Ready)
        p.set('LINE_IN.Request',False);p.scan()
        self.assertTrue(p.status.Ready)
        p.set('LINE_IN.Request',True)
        p.set('LINE_IN.RequestSequence',9);p.set('LINE_IN.Fault',True);p.scan()
        self.assertFalse(p.status.Ready)
        p.set('LINE_IN.Fault',False);p.set('LINE_IN.ApplyRequest',True)
        p.set('LineMarkingEnabled',False);p.scan()
        self.assertTrue(p.status.Ready)
        self.assertFalse(p.status.Request)
        self.assertFalse(p.status.ApplyRequest)
        p.set('LineMarkingEnabled',True);p.pc_auto=False
        p.publish_pc(marking=False).scan()
        self.assertTrue(p.status.Ready)  # Windows still admits intentional bypasses.
        p.wait(3050)
        self.assertFalse(p.status.Ready)
        self.assertTrue(started(LINE_FILES[1]).status.Ready)

    def test_winder_requests_a_new_cycle_for_rewrapping_the_same_roll(self):
        p=started()
        first_ticket=p.status.ActiveJobSequence
        first=p.status.RequestSequence
        p.set('LINE_IN.ApplyRequest',True)
        self.assertEqual(p.scan().status.ApplyRequestSequence,first)
        self.assertTrue(p.command(4,job=first).get('CommandPulse'))
        p.set('LINE_IN.Request',False)
        p.set('LINE_IN.ApplyRequest',False)
        p.scan()
        p.set('LINE_IN.Request',True)
        self.assertEqual(p.scan().status.RequestSequence,0)
        self.assertEqual(p.status.ActiveJobSequence,first_ticket+1)
        self.assertEqual(assign(p,49).status.RequestSequence,49)
        self.assertEqual(p.status.UnitNumber,17)

    def test_pc_loss_raises_line_fault_and_hmi_disable_survives_reconnect(self):
        p=started();self.assertTrue(p.get('PcConnected'));self.assertTrue(p.get('MarkingAvailable'))
        p.pc_auto=False;p.wait(3050)
        self.assertFalse(p.get('PcConnected'));self.assertTrue(p.get('PcCommunicationFault'))
        self.assertTrue(p.status.Fault);self.assertEqual(p.status.FaultCode,16)
        p.set('LineMarkingEnabled',False);p.scan()
        self.assertFalse(p.get('PcCommunicationFault'));self.assertFalse(p.status.Fault);self.assertFalse(p.get('MarkingEnabled'))
        p.publish_pc().scan();self.assertFalse(p.get('PcConnected'))
        p.publish_pc().scan();self.assertTrue(p.get('PcConnected'))
        self.assertFalse(p.get('LineMarkingEnabled'));self.assertFalse(p.get('MarkingAvailable'))
        p.command(4,job=9);self.assertFalse(p.get('CommandPulse'))
    def test_pc_mode_uses_one_bit_and_never_changes_local_hmi_or_emits_commands(self):
        p=started();p.pc_auto=False
        p.publish_pc(marking=True,automatic=False).scan()
        self.assertTrue(p.get('PcConnected'));self.assertTrue(p.get('MarkingEnabled'));self.assertTrue(p.get('MarkingAvailable'))
        p.publish_pc(marking=False).scan()
        self.assertTrue(p.get('LineMarkingEnabled'));self.assertFalse(p.get('MarkingEnabled'));self.assertFalse(p.get('PcCommunicationFault'))
        self.assertFalse(p.get('CommandPulse'));self.assertFalse(p.get('CommandRejected'))
    def test_stale_epoch_and_partial_pc_state_cannot_keep_pc_online(self):
        for fault in ['epoch','odd','frozen_counter']:
            p=started();p.pc_auto=False
            for _ in range(32):
                old=p.get('HMI_CMD.PcHeartbeat');p.publish_pc(epoch=999 if fault=='epoch' else None)
                if fault=='odd':p.set('HMI_CMD.PcStateRevision',p.get('HMI_CMD.PcStateRevision')+1)
                if fault=='frozen_counter':p.set('HMI_CMD.PcHeartbeat',old)
                p.scan(100)
            self.assertFalse(p.get('PcConnected'));self.assertTrue(p.get('PcCommunicationFault'))
    def test_applicator_logic_is_the_same_reviewed_fb(self):
        source=(ROOT/'Labeller_S7_V44_V45_V46.scl').read_text(encoding='utf-8-sig')
        fb=(BASE/'02_FB_LABELLER.scl').read_text(encoding='utf-8-sig').strip()
        self.assertIn(fb,source)
        self.assertIn('DATA_BLOCK "DB_LABELLER_S7"\n{ S7_Optimized_Access := \'FALSE\' }',source)

    def test_line_run_heartbeat_and_direct_db_update(self):
        p=started();self.assertTrue(p.status.ProgramRunning);self.assertEqual(p.status.ContractVersion,6)
        self.assertEqual(p.diag.InterfaceVersion,6)
        revision=p.status.ReadRevision
        p.scan();self.assertEqual(p.status.ReadRevision,revision)
        p.pc_auto=False;p.publish_pc();p.scan();self.assertEqual(p.status.Heartbeat,p.get('HMI_CMD.PcHeartbeat'))
        p.set('LINE_IN.ProductCode','Артикул-123');p.set('LINE_IN.Request',True);p.set('LINE_IN.RequestSequence',9);p.scan()
        self.assertEqual(p.status.ProductCode,'Артикул-123');self.assertEqual(p.status.RequestSequence,9)
    def test_line_command_pulse_and_consecutive_duplicate(self):
        for code in [4,5,6]:
            p=started().command(code,job=9)
            self.assertTrue(p.get('CommandPulse'));self.assertEqual(p.get('Code'),code)
            p.scan();self.assertFalse(p.get('CommandPulse'))
            p.command(code,job=9);self.assertFalse(p.get('CommandPulse'))
    def test_winder_holds_completion_for_current_request_and_palletizer_keeps_pulse(self):
        for source in LINE_FILES:
            with self.subTest(source=source.name):
                p=started(source).command(4,job=9)
                self.assertTrue(p.get('CommandPulse'))
                self.assertEqual(p.get('Code'),4)
                p.scan()
                self.assertTrue(p.status.Request)
                self.assertFalse(p.get('CommandPulse'))
                self.assertEqual(p.get('Code'),4 if source==LINE_FILES[0] else 0)
                self.assertEqual(p.get('LastCode'),4)
                p.set('LINE_IN.RequestSequence',10)
                p.scan()
                self.assertEqual(p.get('Code'),0)
                self.assertFalse(p.get('CommandPulse'))
                if source==LINE_FILES[0]:assign(p,10)
                p.set('HMI_CMD.RequestSequence',10)
                p.command(4,job=10)
                self.assertTrue(p.get('CommandPulse'))
                self.assertEqual(p.get('Code'),4)

    def test_winder_requests_an_id_when_the_roll_changes_with_held_requests(self):
        p=started()
        p.set('LINE_IN.UnitNumber',1131)
        p.set('LINE_IN.ApplyRequest',True)
        p.scan()
        self.assertEqual(p.status.RequestSequence,0)
        self.assertEqual(p.status.ApplyRequestSequence,0)
        old_ticket=p.status.ActiveJobSequence
        assign(p,400)
        p.command(4,job=400).scan()
        self.assertEqual(p.get('Code'),4)
        self.assertEqual(p.get('JobSequence'),400)
        p.set('LINE_IN.UnitNumber',1132)
        p.scan()
        self.assertEqual(p.status.ActiveJobSequence,old_ticket+1)
        p.set('HMI_CMD.RequestSequence',old_ticket)
        p.command(7,job=400)
        self.assertEqual(p.status.RequestSequence,0)
        self.assertEqual(p.get('Code'),0)
        assign(p,450)
        self.assertEqual(p.status.ApplyRequestSequence,450)
        p.command(4,job=450).scan()
        self.assertEqual(p.get('Code'),4)
        p.set('LINE_IN.Request',False)
        p.set('LINE_IN.ApplyRequest',False)
        self.assertEqual(p.scan().get('Code'),0)

    def test_winder_reoffers_same_roll_only_for_active_uncompleted_cycle(self):
        p=started()
        ticket=p.status.ActiveJobSequence
        p.set('HMI_CMD.RequestSequence',ticket)
        self.assertTrue(p.command(8,job=9).get('CommandRejected'))
        p.set('LINE_IN.ApplyRequest',True)
        p.set('HMI_CMD.RequestSequence',ticket+1)
        self.assertTrue(p.command(8,job=9).get('CommandRejected'))
        p.set('HMI_CMD.RequestSequence',ticket)
        self.assertTrue(p.command(8,job=8).get('CommandRejected'))
        p.set('HMI_CMD.RequestSequence',9)
        p.command(5,job=9)
        p.set('HMI_CMD.RequestSequence',ticket)
        p.command(8,job=9)
        self.assertTrue(p.status.Request and p.status.ApplyRequest)
        self.assertEqual(p.status.UnitNumber,17)
        self.assertEqual(p.status.ActiveJobSequence,ticket+1)
        self.assertEqual(p.status.RequestSequence,0)
        self.assertEqual(p.status.ApplyRequestSequence,0)
        self.assertEqual(p.get('Code'),0)
        self.assertFalse(p.get('CommandPulse'))
        p.command(8,job=9)
        self.assertEqual(p.status.ActiveJobSequence,ticket+1)
        assign(p,11)
        self.assertEqual(p.status.RequestSequence,11)
        self.assertEqual(p.status.ApplyRequestSequence,11)
        p.set('HMI_CMD.RequestSequence',9)
        self.assertFalse(p.command(4,job=9).get('CommandPulse'))
        p.set('HMI_CMD.RequestSequence',11)
        self.assertTrue(p.command(4,job=11).get('CommandPulse'))
        p.set('HMI_CMD.RequestSequence',ticket+1)
        self.assertTrue(p.command(8,job=11).get('CommandRejected'))
        self.assertEqual(p.status.RequestSequence,11)
        self.assertEqual(p.get('Code'),4)

    def test_winder_restores_completion_in_the_new_epoch_after_pc_resends_it(self):
        p=started().command(4,job=9)
        p.set('FirstScan',True)
        self.assertEqual(p.scan().get('Code'),0)
        p.set('FirstScan',False)
        p.publish_pc().scan()
        p.publish_pc().scan()
        self.assertEqual(p.get('Code'),0)
        self.assertTrue(p.command(4,job=9).get('CommandPulse'))
        self.assertEqual(p.scan().get('Code'),4)
        self.assertFalse(p.command(4,job=9).get('CommandPulse'))

    def test_winder_does_not_confirm_a_new_roll_with_a_reused_explicit_sequence(self):
        p=started()
        p.set('LINE_IN.ApplyRequest',True)
        p.set('LINE_IN.ApplyRequestSequence',9)
        self.assertEqual(p.command(4,job=9).get('Code'),4)
        p.set('LINE_IN.UnitNumber',1132)
        self.assertEqual(p.scan().get('Code'),0)
        self.assertFalse(p.command(4,job=9).get('CommandPulse'))
        self.assertEqual(p.get('Code'),0)

    def test_winder_new_instance_restores_held_roll_id_from_exchange_db(self):
        p=Line()
        p.set('HMI_STS.Request',True)
        p.set('HMI_STS.ApplyRequest',True)
        p.set('HMI_STS.ContractVersion',5)
        p.set('HMI_STS.MachinePermit',True)
        p.set('HMI_STS.PrintPermitSequence',100)
        p.set('HMI_STS.ActiveJobSequence',12)
        p.set('HMI_STS.RequestSequence',40)
        p.set('HMI_STS.ApplyRequestSequence',40)
        p.set('HMI_STS.UnitNumber',1131)
        p.set('LINE_IN.UnitNumber',1131)
        p.set('LINE_IN.Request',True)
        p.set('LINE_IN.ApplyRequest',True)
        p.scan().scan()
        self.assertEqual(p.status.RequestSequence,40)
        p.set('LINE_IN.UnitNumber',1132)
        self.assertEqual(p.scan().status.RequestSequence,0)
        self.assertEqual(p.status.ActiveJobSequence,13)

    def test_blank_exchange_waits_for_clean_inputs_and_ignores_a_stale_assignment(self):
        p=Line();p.set('LINE_IN.Request',True);p.set('LINE_IN.UnitNumber',17)
        p.scan();p.publish_pc().scan();p.publish_pc().scan()
        p.command(7,job=200).scan()
        self.assertTrue(p.status.ApplyPermit)
        self.assertFalse(p.status.MachinePermit)
        p.set('LINE_IN.Request',False);p.scan()
        p.set('LINE_IN.Request',True);p.scan()
        self.assertTrue(p.status.MachinePermit)
        self.assertEqual(assign(p,300).status.RequestSequence,300)
        self.assertEqual(assign(p,301).status.RequestSequence,300)

    def test_winder_accepts_a_later_manual_result_for_the_same_held_apply(self):
        p=started().command(5,job=9)
        self.assertTrue(p.get('CommandPulse'))
        p.command(4,job=9)
        self.assertFalse(p.get('CommandPulse'))
        p.set('LINE_IN.Request',False)
        p.set('LINE_IN.ApplyRequest',True)
        p.set('LINE_IN.ApplyRequestSequence',9)
        p.command(4,job=9)
        self.assertTrue(p.get('CommandPulse'))
        self.assertEqual(p.get('Code'),4)
        p.command(4,job=9)
        self.assertFalse(p.get('CommandPulse'))

    def test_line_odd_revision_bad_token_and_old_epoch_do_not_pulse(self):
        for kwargs in [{'revision':3},{'token':0},{'epoch':99}]:
            p=started().command(4,job=9,**kwargs);self.assertFalse(p.get('CommandPulse'))
    def test_stop_run_absorbs_the_old_command_and_changes_epoch(self):
        p=started().command(6,job=9);epoch=p.status.RunEpoch
        p.set('FirstScan',True);p.scan();self.assertFalse(p.status.ProgramRunning)
        p.set('FirstScan',True);p.scan()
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
        p=started();p.set('LINE_IN.Request',False);p.command(4,job=9);self.assertFalse(p.get('CommandPulse'))

if __name__=='__main__':unittest.main(verbosity=2)

