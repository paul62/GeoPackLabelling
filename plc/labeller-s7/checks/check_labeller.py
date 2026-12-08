"""Behavior checks running generated FB SCL through the limited scan interpreter."""
from pathlib import Path
import csv
import io
import json
import unittest
from scl_scan import Scan, started

ROOT = Path(__file__).resolve().parents[1]


def printing():
    p = started().command(1).wait(120)
    assert p.status.CycleState == 10 and p.status.PrintPermitSequence == 1
    return p


def holding():
    p = printing()
    p.set('LabelPresent', True)
    p.wait(120)
    assert p.status.CycleState == 20 and p.status.PrintedSequence == 1
    return p


def moving():
    p = holding().command(2)
    p.set('Home', False)
    p.scan()
    assert p.status.CycleState == 30
    return p


def returning():
    p = moving()
    p.set('PadContact', True)
    p.scan()
    assert p.status.CycleState == 40
    return p


def set_marking(p, enabled):
    p.pc_marking = enabled
    p.publish_pc(marking=enabled)


def request_service(p):
    set_marking(p, False)


class LabellerChecks(unittest.TestCase):
    def test_applicator_publishes_both_contract_versions_for_the_pc(self):
        p = started()
        self.assertTrue(p.status.ProgramRunning)
        self.assertEqual(p.status.ContractVersion, 4)
        self.assertEqual(p.diag.InterfaceVersion, 4)
        self.assertTrue(p.diag.FirmwareVersionKnown)
        self.assertEqual((p.diag.FirmwareMajor, p.diag.FirmwareMinor), (4, 13))
        self.assertEqual(p.status.Heartbeat, p.get('HMI_CMD.PcHeartbeat'))

    def fault(self, plc, code):
        self.assertEqual(plc.status.CycleState, 250)
        self.assertEqual(plc.status.FaultCode, code)

    def test_complete_cycle_and_single_success_pulse(self):
        p = returning()
        self.assertTrue(p.get('BackValve'))
        self.assertFalse(p.get('Vacuum'))
        self.assertFalse(p.get('ForwardValve'))
        p.set('LabelPresent', False)
        p.set('PadContact', False)
        p.wait(320)
        self.assertEqual(p.status.AppliedSequence, 0)
        p.set('Home', True)
        p.scan()
        self.assertTrue(p.get('BackValve'))
        self.assertEqual(p.status.AppliedSequence, 1)
        self.assertEqual(p.diag.CompletedCount, 1)
        self.assertTrue(p.get('AppliedPulse'))
        p.scan()
        self.assertFalse(p.get('AppliedPulse'))
        self.assertTrue(p.status.BackActive)
        p.command(2)
        self.assertEqual(p.diag.CommandResult, 2)
        self.assertEqual(p.diag.CompletedCount, 1)
        self.assertEqual(p.status.CycleState, 0)

    def test_back_valve_depends_only_on_enable_and_descent(self):
        p = started()
        self.assertTrue(p.status.BackActive)
        p.set('PadContact', True)
        p.scan()
        self.assertTrue(p.status.BackActive)
        p.set('PadContact', False)
        p.scan()
        self.assertTrue(p.status.BackActive)
        p.set('LabelPresent', True)
        self.fault(p.command(1), 1)
        self.assertTrue(p.status.BackActive)
        p.set('Enable', False)
        p.scan()
        self.assertFalse(p.status.BackActive)
        p.set('Enable', True)
        p.scan()
        self.assertTrue(p.status.BackActive)
        p = holding()
        self.assertTrue(p.status.BackActive)
        p.command(2)
        self.assertTrue(p.status.ForwardActive)
        self.assertFalse(p.status.BackActive)

    def test_preparation_requires_separate_apply(self):
        p = holding().wait(1000)
        self.assertTrue(p.get('Vacuum'))
        self.assertFalse(p.get('Blow'))
        self.assertFalse(p.get('ForwardValve'))
        self.assertEqual(p.status.AppliedSequence, 0)

    def test_print_window_ignores_sensor_waves_and_preserves_vacuum_overlap(self):
        p = started()
        p.set('HMI_CMD.RequestSequence', 200)
        p.command(1)
        self.assertTrue(p.get('Blow'))
        self.assertFalse(p.status.PrintPermitSequence)
        p.wait(120)
        self.assertTrue(p.status.PrintPermitSequence)
        p.set('LabelPresent', True)
        p.wait(30)
        p.set('LabelPresent', False)
        p.wait(80)
        self.assertTrue(p.get('Blow'))
        self.assertFalse(p.get('Vacuum'))
        self.assertFalse(p.status.Fault)
        p.set('LabelPresent', True)
        p.wait(65)
        self.assertTrue(p.get('Blow'))
        self.assertTrue(p.get('Vacuum'))
        self.assertFalse(p.status.LabelReady)
        p.wait(100)
        self.assertFalse(p.get('Blow'))
        self.assertTrue(p.get('Vacuum'))
        self.assertTrue(p.status.LabelReady)
        self.assertEqual(p.status.PrintedSequence,1)

    def test_print_window_faults_if_sensor_is_empty_at_its_end(self):
        p = started()
        p.set('HMI_CMD.RequestSequence', 200)
        p.command(1).wait(120)
        p.set('LabelPresent', True)
        p.wait(50)
        p.set('LabelPresent', False)
        self.fault(p.wait(200), 6)
        self.assertFalse(p.get('Vacuum'))

    def test_wait_for_apply_has_a_bounded_timeout(self):
        p = started()
        p.get('HMI_SET').SetRevision = 4
        p.get('HMI_SET').AwaitApplyTimeout_ms = 1000
        p.scan().command(1).wait(120)
        p.set('LabelPresent', True)
        p.wait(120)
        self.fault(p.wait(1050), 18)
        self.assertEqual(p.status.AppliedSequence, 0)

    def test_first_fault_is_latched_until_reset(self):
        p = moving()
        p.set('LabelPresent', False)
        p.scan()
        p.set('Home', True)
        self.fault(p.scan(), 7)
        count = p.diag.FaultCount
        p.set('Enable', False)
        p.wait(50)
        self.fault(p, 7)
        self.assertEqual(p.diag.FaultCount, count)

    def test_apply_arriving_after_deadline_cannot_bypass_timeout(self):
        p = started()
        p.get('HMI_SET').SetRevision = 4
        p.get('HMI_SET').AwaitApplyTimeout_ms = 1000
        p.scan().command(1).wait(120)
        p.set('LabelPresent', True)
        p.wait(120).scan()
        p.now += 1050
        self.fault(p.command(2), 18)
        self.assertEqual(p.diag.CommandResult, 25)

    def test_prepare_sensor_interlocks(self):
        for field, value, code in [('LabelPresent', True, 1), ('PadContact', True, 2),
            ('Home', False, 3), ('LowerLimit', True, 4)]:
            with self.subTest(field=field):
                p = started()
                p.set(field, value)
                self.fault(p.command(1), code)
                self.assertEqual(p.status.PrintPermitSequence, 0)
                self.assertEqual(p.diag.CommandResult, 25)

    def test_blow_lead_before_print_permission(self):
        p = started().command(1)
        self.assertEqual(p.status.CycleState, 5)
        self.assertTrue(p.get('Blow'))
        self.assertEqual(p.status.PrintPermitSequence, 0)
        p.wait(60)
        self.assertEqual(p.status.PrintPermitSequence, 0)
        p.wait(60)
        self.assertEqual(p.status.PrintPermitSequence, 1)

    def test_label_during_air_assist_rejects_before_printing(self):
        p = started().command(1)
        p.set('LabelPresent', True)
        self.fault(p.scan(), 1)
        self.assertEqual(p.status.PrintPermitSequence, 0)

    def test_label_deadline_faults_without_printer_feedback(self):
        p = started()
        p.get('HMI_SET').SetRevision = 4
        p.get('HMI_SET').PrintTimeout_ms = 500
        p.scan().command(1).wait(120)
        self.fault(p.wait(550), 6)
        self.assertFalse(p.status.Ready)
        p.set('LabelPresent', True)
        p.scan()
        self.assertEqual(p.status.PrintedSequence, 0)
        self.assertFalse(p.get('ForwardValve'))

    def test_label_lost_while_holding(self):
        p = holding()
        p.set('LabelPresent', False)
        self.fault(p.scan(), 7)

    def test_full_automatic_stroke_without_pad_contact_faults_and_retracts(self):
        p = moving()
        p.set('LowerLimit', True)
        self.fault(p.scan(), 24)
        self.assertFalse(p.get('ForwardValve'))
        self.assertTrue(p.get('BackValve'))
        self.assertEqual(p.status.AppliedSequence, 0)

    def test_pad_contact_at_lower_limit_retracts_in_automatic_mode(self):
        p = moving()
        p.set('LowerLimit', True)
        p.set('PadContact', True)
        p.scan()
        self.assertEqual(p.status.CycleState, 40)
        self.assertFalse(p.get('ForwardValve'))
        self.assertTrue(p.get('BackValve'))

    def test_label_loss_during_forward_retracts_then_latches_fault(self):
        for contact in (False, True):
            with self.subTest(contact=contact):
                p = moving()
                p.set('LabelPresent', False)
                p.set('PadContact', contact)
                p.scan()
                self.assertEqual(p.status.CycleState, 40)
                self.assertFalse(p.get('ForwardValve'))
                self.assertTrue(p.get('BackValve'))
                self.assertFalse(p.get('Vacuum'))
                p.set('PadContact', False)
                p.wait(350)
                self.assertTrue(p.get('BackValve'))
                p.set('Home', True)
                self.fault(p.scan(), 7)
                self.assertEqual(p.status.AppliedSequence, 0)
                self.assertEqual(p.diag.CompletedCount, 0)

    def test_label_loss_return_still_checks_timeout_and_enable(self):
        p = moving()
        p.set('LabelPresent', False)
        self.fault(p.scan().wait(5050), 10)
        p = moving()
        p.set('LabelPresent', False)
        p.scan()
        p.set('Enable', False)
        self.fault(p.scan(), 11)

    def test_forward_timeout(self):
        self.fault(moving().wait(5050), 8)

    def test_contact_at_home_is_contradictory(self):
        p = holding().command(2)
        p.set('PadContact', True)
        self.fault(p.scan(), 14)

    def test_label_release_timeout(self):
        self.fault(returning().wait(350), 9)

    def test_return_timeout(self):
        p = returning()
        p.set('LabelPresent', False)
        p.set('PadContact', False)
        self.fault(p.wait(5050), 10)

    def test_early_home_does_not_bypass_release_delay(self):
        p = returning()
        p.set('LabelPresent', False)
        p.set('PadContact', False)
        p.set('Home', True)
        p.scan()
        self.assertEqual(p.status.AppliedSequence, 0)
        p.wait(320)
        self.assertEqual(p.status.AppliedSequence, 1)

    def test_apply_with_wrong_job_is_rejected(self):
        p = holding().command(2, job=2)
        self.assertEqual(p.status.CycleState, 20)
        self.assertEqual(p.diag.CommandResult, 22)
        self.assertFalse(p.get('ForwardValve'))

    def test_enable_loss_aborts_a_prepared_label_and_motion(self):
        for p in (moving(), holding()):
            p.set('Enable', False)
            self.fault(p.scan(), 11)

    def test_old_and_duplicate_jobs_cannot_reprint(self):
        p = printing().command(1)
        self.assertEqual(p.diag.CommandResult, 2)
        self.assertEqual(p.status.CycleState, 10)
        p = started().command(1, job=5)
        p.set('Enable', False)
        p.scan()
        p.set('Enable', True)
        p.command(3)
        p.command(1, job=4)
        self.assertEqual(p.diag.CommandResult, 21)
        self.assertEqual(p.status.CycleState, 0)

    def test_partial_command_is_not_executed(self):
        p = started()
        cmd = p.get('HMI_CMD')
        cmd.CommandRevision = 3
        cmd.JobSequence, cmd.CommandCode, cmd.RunEpoch = 1, 1, 1
        cmd.ContractToken = 4 ^ 0x504C0004
        p.wait(100)
        self.assertEqual(p.status.CycleState, 0)
        cmd.CommandRevision = 4
        p.scan()
        self.assertEqual(p.status.CycleState, 5)

    def test_bad_token_and_epoch_are_rejected_once(self):
        for args, result in [({'token': 0}, 10), ({'epoch': 100}, 12)]:
            with self.subTest(args=args):
                p = started().command(1, **args)
                self.assertEqual(p.diag.CommandResult, result)
                self.assertEqual(p.diag.RejectedCount, 1)
                p.wait(100)
                self.assertEqual(p.diag.RejectedCount, 1)
                self.assertEqual(p.status.CycleState, 0)

    def test_line_command_not_accepted_by_applicator(self):
        p = started().command(4)
        self.assertEqual(p.diag.CommandResult, 14)

    def test_stop_run_absorbs_old_command_and_never_resumes_motion(self):
        old = moving()
        new = Scan()
        for name in ['EpochCounter', 'HighestJob', 'ActiveJob', 'PrintedJob', 'AppliedJob', 'CompletedCount']:
            new.set(name, old.get(name))
        new.set('HMI_CMD', old.get('HMI_CMD'))
        for pin in old.input_pins:
            new.set(pin, old.get(pin))
        new.set('Enable', True)
        new.set('FirstScan', True)
        new.scan()
        self.assertFalse(new.status.Fault)
        self.assertFalse(new.status.Ready)
        self.assertEqual(new.status.RunEpoch, 2)
        self.assertEqual(new.status.PrintedSequence, 1)
        new.set('FirstScan', False)
        new.pc_auto = True
        new.wait(220)
        self.assertTrue(new.status.Ready)
        self.fault(new.command(1, job=2), 1)
        self.assertEqual(new.diag.CommandResult, 25)
        self.assertFalse(new.status.Ready)
        self.assertFalse(new.get('ForwardValve'))
        self.assertTrue(new.get('BackValve'))
        new.set('Home', True)
        new.set('LabelPresent', False)
        new.command(1, epoch=1)
        self.assertEqual(new.diag.CommandResult, 12)
        new.command(3, job=3).scan()
        self.assertEqual(new.status.CycleState, 0)
        self.assertTrue(new.status.Ready)
        new.command(1)
        self.assertEqual(new.diag.CommandResult, 2)
        self.assertEqual(new.status.CycleState, 0)
        new.command(1, job=2)
        self.assertEqual(new.status.CycleState, 5)

    def test_first_scan_clears_the_old_fault_and_waits_for_fresh_heartbeat(self):
        p = started()
        p.set('Enable', False)
        self.fault(p.scan(), 11)
        faults = p.diag.FaultCount
        p.set('FirstScan', True)
        p.set('Enable', True)
        p.pc_auto = False
        p.scan()
        self.assertEqual(p.status.FaultCode, 0)
        self.assertEqual(p.diag.FaultCount, faults)
        self.assertFalse(p.status.Fault)
        self.assertFalse(p.status.Ready)
        p.set('FirstScan', False)
        p.publish_pc().scan()
        self.assertFalse(p.status.Ready)
        p.publish_pc().scan()
        self.assertTrue(p.status.Ready)
        self.assertFalse(p.get('PrintPermit'))
        self.assertFalse(p.get('AppliedPulse'))

    def test_reinitialized_instance_reconnects_without_cpu_firstscan(self):
        p = Scan()
        p.set('"DB_LABELLER_S7".HMI_STS.RunEpoch', 17)
        p.set('HMI_CMD.CommandRevision', 2)
        p.set('HMI_CMD.ContractToken', 2 ^ 0x504C0004)
        p.set('HMI_CMD.CommandCode', 1)
        p.set('HMI_CMD.JobSequence', 9)
        p.set('HMI_CMD.RunEpoch', 17)
        p.scan()
        self.assertFalse(p.status.ProgramRunning)
        self.assertEqual(p.status.RunEpoch, 18)
        self.assertEqual(p.get('LastRevision'), 2)
        p.publish_pc().scan()
        p.publish_pc().scan()
        self.assertTrue(p.status.ProgramRunning)
        self.assertTrue(p.diag.PcHeartbeatHealthy)
        self.assertEqual(p.status.Heartbeat, p.get('HMI_CMD.PcHeartbeat'))
        self.assertFalse(p.status.Fault)
        self.assertFalse(p.diag.RestartRequiredReset)
        self.assertFalse(p.get('ForwardValve'))

    def test_epoch_cannot_wrap_and_reuse_old_run(self):
        p = Scan()
        p.set('EpochCounter', 2**32 - 1)
        p.set('FirstScan', True)
        p.scan()
        self.fault(p, 23)
        self.assertTrue(p.diag.EpochExhausted)
        self.assertFalse(p.status.ProgramRunning)

    def test_command_revision_wrap(self):
        p = started()
        p.set('LastRevision', 2**32 - 2)
        p.command(1, revision=0)
        self.assertEqual(p.status.CycleState, 5)
    def test_idle_status_does_not_request_publication_every_scan(self):
        p = started().scan()
        p.pc_auto = False
        revision = p.status.ReadRevision
        p.wait(100)
        self.assertEqual(p.status.ReadRevision, revision)
        p.publish_pc()
        p.scan()
        self.assertNotEqual(p.status.ReadRevision, revision)
        self.assertEqual(p.status.Heartbeat, p.get('HMI_CMD.PcHeartbeat'))
        p.scan()
        self.assertEqual(p.status.Heartbeat, p.get('HMI_CMD.PcHeartbeat'))

    def test_invalid_settings_not_applied_and_cycle_settings_frozen(self):
        p = printing()
        settings = p.get('HMI_SET')
        settings.SetRevision, settings.PrintTimeout_ms = 4, 100
        p.scan()
        self.assertTrue(p.diag.SettingsPending)
        self.assertEqual(p.get('ActiveSet.PrintTimeout_ms'), 15000)
        p = started()
        p.get('HMI_SET').SetRevision = 4
        p.get('HMI_SET').ReturnTimeout_ms = 10
        p.scan()
        self.assertTrue(p.diag.SettingsRejected)
        self.assertEqual(p.diag.SettingsAppliedRevision, 2)

    def test_service_request_midcycle_aborts_safely(self):
        p = holding()
        request_service(p)
        self.fault(p.scan(), 22)

    def test_service_follows_the_marking_checkbox(self):
        p = started()
        self.assertTrue(p.status.Ready)
        self.assertFalse(p.status.ServiceModeActive)
        set_marking(p, False)
        p.scan()
        self.assertTrue(p.status.Ready)
        self.assertTrue(p.status.ServiceModeActive)
        p.set('HMI_CMD.ManualVacuum', True)
        p.scan()
        self.assertTrue(p.get('Vacuum'))
        set_marking(p, True)
        p.scan()
        self.assertFalse(p.status.ServiceModeActive)
        self.assertFalse(p.get('Vacuum'))
        set_marking(p, False)
        p.scan()
        self.assertFalse(p.status.ServiceModeActive)
        self.assertFalse(p.get('Vacuum'))
        p.set('HMI_CMD.ManualVacuum', False)
        p.scan()
        self.assertTrue(p.status.ServiceModeActive)

    def test_manual_stale_request_requires_release_before_arming(self):
        p = started()
        request_service(p)
        p.get('HMI_CMD').ManualVacuum = True
        p.scan()
        self.assertFalse(p.status.ServiceModeActive)
        self.assertFalse(p.get('Vacuum'))
        p.get('HMI_CMD').ManualVacuum = False
        p.scan()
        self.assertTrue(p.status.ServiceModeActive)
        p.get('HMI_CMD').ManualVacuum = True
        p.scan()
        self.assertTrue(p.get('Vacuum'))
        self.assertTrue(p.status.VacuumActive)
        set_marking(p, True)
        p.scan()
        self.assertFalse(p.status.VacuumActive)

    def test_manual_contact_or_back_retracts_and_held_forward_cannot_restart(self):
        for trigger in ('PadContact', 'PadContactWithRelease', 'ManualBack'):
            with self.subTest(trigger=trigger):
                p = started()
                request_service(p)
                p.scan()
                p.set('HMI_CMD.ManualForward', True)
                p.scan()
                self.assertTrue(p.get('ForwardValve'))
                p.set('Home', False)
                if trigger == 'ManualBack':
                    p.set('HMI_CMD.ManualBack', True)
                else:
                    p.set('PadContact', True)
                    if trigger == 'PadContactWithRelease':
                        p.set('HMI_CMD.ManualForward', False)
                p.scan()
                self.assertTrue(p.get('BackValve'))
                self.assertFalse(p.get('ForwardValve'))
                self.assertTrue(p.status.ServiceModeActive)
                p.set('PadContact', False)
                p.set('HMI_CMD.ManualBack', False)
                if trigger == 'PadContactWithRelease':
                    p.set('HMI_CMD.ManualForward', True)
                p.scan()
                self.assertTrue(p.get('BackValve'))
                p.set('Home', True)
                p.wait(6000)
                self.assertTrue(p.get('BackValve'))
                self.assertFalse(p.get('ForwardValve'))
                self.assertTrue(p.status.ServiceModeActive)
                p.set('HMI_CMD.ManualForward', False)
                p.scan()
                p.set('HMI_CMD.ManualForward', True)
                p.scan()
                self.assertTrue(p.get('ForwardValve'))

    def test_service_contact_present_before_forward_cannot_start_motion(self):
        p = started()
        request_service(p)
        p.set('Home', False)
        p.set('PadContact', True)
        p.scan()
        p.set('HMI_CMD.ManualForward', True)
        self.fault(p.scan(), 2)
        p.set('HMI_CMD.ManualForward', False)
        p.command(3).scan()
        self.assertTrue(p.status.ServiceModeActive)
        self.assertFalse(p.get('ForwardValve'))
        self.assertTrue(p.get('BackValve'))
        p.set('HMI_CMD.ManualBack', True)
        p.scan()
        self.assertTrue(p.get('BackValve'))

    def test_service_lower_limit_holds_until_back_contact_or_auto(self):
        for trigger in ('ManualBack', 'PadContact', 'Auto'):
            with self.subTest(trigger=trigger):
                p = started()
                request_service(p)
                p.scan()
                p.set('HMI_CMD.ManualForward', True)
                p.scan()
                p.set('Home', False)
                p.set('LowerLimit', True)
                p.wait(6000)
                self.assertTrue(p.status.ServiceModeActive)
                self.assertTrue(p.status.ForwardActive)
                self.assertFalse(p.status.BackActive)
                if trigger == 'Auto':
                    set_marking(p, True)
                elif trigger == 'ManualBack':
                    p.set('HMI_CMD.ManualBack', True)
                else:
                    p.set('PadContact', True)
                p.scan()
                self.assertFalse(p.status.Fault)
                self.assertFalse(p.status.ForwardActive)
                self.assertTrue(p.status.BackActive)
                p.set('LowerLimit', False)
                p.set('PadContact', False)
                p.set('Home', True)
                p.wait(6000)
                self.assertFalse(p.status.Fault)
                self.assertFalse(p.status.ForwardActive)
                self.assertTrue(p.status.BackActive)

    def test_service_holds_at_top_and_retracts_when_descent_is_released(self):
        p = started()
        request_service(p)
        p.scan()
        self.assertTrue(p.status.BackActive)
        p.set('Home', False)
        p.scan()
        self.assertTrue(p.status.BackActive)
        p.set('Home', True)
        p.set('HMI_CMD.ManualForward', True)
        p.scan()
        self.assertTrue(p.status.ForwardActive)
        self.assertFalse(p.status.BackActive)
        p.set('Home', False)
        p.set('HMI_CMD.ManualForward', False)
        p.scan()
        self.assertFalse(p.status.ForwardActive)
        self.assertTrue(p.status.BackActive)
        p.set('HMI_CMD.ManualBack', True)
        p.scan()
        self.assertTrue(p.status.BackActive)
        p.set('Home', True)
        p.set('HMI_CMD.ManualBack', False)
        p.scan()
        self.assertTrue(p.status.BackActive)

    def test_service_direction_interlocks_do_not_raise_a_conflict(self):
        p = started()
        request_service(p)
        p.scan()
        for name in ('ManualBlow', 'ManualVacuum'):
            p.set('HMI_CMD.' + name, True)
        p.scan()
        self.assertTrue(p.status.BlowActive)
        self.assertTrue(p.status.VacuumActive)
        p.set('HMI_CMD.ManualForward', True)
        p.scan()
        self.assertTrue(p.status.ForwardActive)
        self.assertFalse(p.status.BlowActive)
        self.assertTrue(p.status.VacuumActive)
        p.set('Home', False)
        p.set('HMI_CMD.ManualBack', True)
        p.scan()
        self.assertFalse(p.status.Fault)
        self.assertTrue(p.status.BackActive)
        self.assertFalse(p.status.ForwardActive)
        self.assertFalse(p.status.VacuumActive)
        p.set('Home', True)
        p.set('HMI_CMD.ManualBack', False)
        p.scan()
        self.assertFalse(p.status.ForwardActive)
        self.assertFalse(p.status.BlowActive)
        self.assertFalse(p.status.VacuumActive)
        p.set('HMI_CMD.ManualVacuum', False)
        p.scan()
        p.set('HMI_CMD.ManualVacuum', True)
        p.scan()
        self.assertTrue(p.status.VacuumActive)

    def test_manual_timeout_and_marking_enabled(self):
        p = started()
        request_service(p)
        p.scan()
        p.get('HMI_CMD').ManualBlow = True
        self.fault(p.wait(5050), 21)
        p = started()
        request_service(p)
        p.scan()
        p.get('HMI_CMD').ManualVacuum = True
        p.scan()
        set_marking(p, True)
        p.scan()
        self.assertFalse(p.get('Vacuum'))

    def test_pc_watchdog_clears_transient_loss_after_two_fresh_changes(self):
        p = started()
        p.pc_auto = False
        p.get('HMI_SET').SetRevision = 4
        p.get('HMI_SET').PcWatchdogEnabled = True
        p.scan()
        p.wait(3050)
        self.fault(p, 16)
        p.publish_pc().scan()
        self.assertFalse(p.diag.PcHeartbeatHealthy)
        p.publish_pc().scan()
        self.assertTrue(p.diag.PcHeartbeatHealthy)
        self.assertFalse(p.status.Fault)
        self.assertEqual(p.status.CycleState, 0)
        self.fault(p.wait(3050), 16)

    def test_third_confirmed_loss_latches_unstable_link_until_manual_reset(self):
        p = started()
        p.pc_auto = False
        for code in (16, 16, 25):
            self.fault(p.wait(3050), code)
            p.publish_pc().scan().publish_pc().scan()
        self.assertTrue(p.diag.PcHeartbeatHealthy)
        self.assertTrue(p.diag.PcCommunicationFault)
        self.fault(p, 25)
        p.command(3)
        self.assertFalse(p.status.Fault)
        self.assertFalse(p.diag.PcCommunicationFault)
        self.fault(p.wait(3050), 16)

    def test_expired_losses_do_not_contribute_to_the_sliding_window(self):
        p = started()
        p.pc_auto = False
        self.fault(p.wait(3050), 16)
        p.publish_pc().scan().publish_pc().scan()
        p.pc_auto = True
        p.scan(57000)
        p.pc_auto = False
        for _ in range(2):
            self.fault(p.wait(3050), 16)
            p.publish_pc().scan().publish_pc().scan()
        self.assertFalse(p.status.Fault)

    def test_pc_reconnect_does_not_restart_interrupted_motion_or_clear_other_faults(self):
        p = moving()
        p.pc_auto = False
        self.fault(p.wait(3050), 16)
        p.publish_pc().scan().publish_pc().scan()
        self.assertFalse(p.status.Fault)
        self.assertFalse(p.get('ForwardValve'))
        self.assertTrue(p.get('BackValve'))
        self.assertEqual(p.status.AppliedSequence, 0)
        p.set('Home', True)
        p.set('LabelPresent', False)
        p.scan().command(1)
        self.assertEqual(p.status.CycleState, 0)
        self.assertFalse(p.get('Blow'))
        p.set('Enable', False)
        self.fault(p.scan(), 11)
        p.set('Enable', True)
        p.wait(3050).publish_pc().scan().publish_pc().scan()
        self.fault(p, 11)

    def test_reset_reports_healthy_and_a_request_still_checks_sensors(self):
        p = started()
        p.set('Enable', False)
        self.fault(p.scan(), 11)
        p.set('Home', False)
        p.set('LabelPresent', True)
        p.command(3)
        self.assertEqual(p.diag.CommandResult, 1)
        self.assertFalse(p.status.Fault)
        self.assertTrue(p.status.Ready)
        self.assertFalse(p.get('ForwardValve'))
        p.set('Enable', True)
        self.fault(p.command(1), 1)
        self.assertFalse(p.get('ForwardValve'))
        self.assertTrue(p.get('BackValve'))
        p.set('Home', True)
        p.set('LabelPresent', False)
        p.command(3, job=2).scan()
        self.assertTrue(p.status.Ready)
        self.assertEqual(p.status.AppliedSequence, 0)

    def test_applicator_publishes_both_wire_revisions_and_optional_cpu_led(self):
        p = started()
        p.set('"DB_LABELLER_S7".HMI_STS.ReadRevision', 4294967294)
        p.led_status.update({1:7,2:4})
        p.scan()
        self.assertEqual(p.status.ReadRevision, 0)
        self.assertEqual(p.diag.ReadRevision, 0)
        self.assertTrue(p.diag.CpuErrorKnown)
        self.assertTrue(p.diag.CpuErrorActive)
        self.assertTrue(p.diag.CpuRunKnown)
        self.assertTrue(p.diag.CpuRunActive)
        p.led_status.update({1:8,2:1})
        p.scan()
        self.assertTrue(p.diag.CpuErrorKnown)
        self.assertFalse(p.diag.CpuErrorActive)
        self.assertTrue(p.diag.CpuRunKnown)
        self.assertFalse(p.diag.CpuRunActive)
        p.led_status[2] = 9
        p.scan()
        self.assertFalse(p.diag.CpuErrorKnown)

    def test_fb_outputs_are_committed_by_the_caller(self):
        plc = started()
        self.assertNotIn('"DB_LABELLER_S7"', plc.source)
        caller = (ROOT / 'source/03_Interface.scl').read_text(encoding='utf-8-sig')
        self.assertIn('HMI_STS_PREVIOUS := "DB_LABELLER_S7".HMI_STS', caller)
        self.assertIn('HMI_STS => #NextStatus', caller)
        self.assertIn('HMI_DIAG => #NextDiag', caller)
        revision = plc.status.ReadRevision
        plc.scan()
        self.assertEqual(plc.status.ReadRevision, revision)
        plc.set('"DB_LABELLER_S7".HMI_DIAG.ReadRevision', revision + 1)
        plc.scan()
        self.assertEqual(plc.status.ReadRevision, revision + 2)
        self.assertEqual(plc.diag.ReadRevision, plc.status.ReadRevision)

    def test_native_mapping_covers_the_four_udts(self):
        contract=json.loads((ROOT/'s7-contract.json').read_text())
        self.assertEqual([s['Name'] for s in contract['Structures']],['HMI_SET','HMI_CMD','HMI_STS','HMI_DIAG'])
        self.assertEqual(contract['TotalBytes'],352)
        self.assertTrue(Scan().get('HMI_SET.PcWatchdogEnabled'))


if __name__ == '__main__':
    unittest.main(verbosity=2)

