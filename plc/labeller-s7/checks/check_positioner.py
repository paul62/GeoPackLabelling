from pathlib import Path
import sys,tempfile,unittest
from scl_scan import Scan
ROOT=Path(__file__).resolve().parents[1]
class Positioner(Scan):
    def __init__(self):
        text=(ROOT/'Positioner.scl').read_text();split=text.index('FUNCTION_BLOCK')
        with tempfile.TemporaryDirectory() as folder:
            p=Path(folder);(p/'01_Types.scl').write_text(text[:split]);(p/'02_FB_LABELLER.scl').write_text(text[split:]);super().__init__(p)
    def scan(self,elapsed=10):
        self.now+=elapsed
        for name,typ,value in self.temporary:self.variables[name]=self.initial(typ,value)
        self.execute(self.code)
        assert not(self.status.ForwardValve and self.status.BackValve)
        return self

def ready():
    p=Positioner();p.set('HMI_SET.Enabled',True);p.set('HMI_SET.TravelTimeout_ms',500)
    p.set('MachinePermit',True);p.set('PadHome',True);p.set('HomeSensor',True)
    p.set('FirstScan',True);p.scan();p.set('FirstScan',False);p.set('HMI_CMD.Reset',True);p.scan();p.set('HMI_CMD.Reset',False);p.scan();return p
class Checks(unittest.TestCase):
    def test_independent_work_home_requests(self):
        p=ready();p.set('HMI_CMD.WorkRequest',True);p.scan();self.assertTrue(p.status.ForwardValve)
        p.set('HomeSensor',False);p.set('WorkSensor',True);p.scan();self.assertTrue(p.status.ApplyPermit);self.assertFalse(p.status.Moving)
        p.set('HMI_CMD.WorkRequest',False);p.scan();p.set('HMI_CMD.HomeRequest',True);p.scan();self.assertTrue(p.status.BackValve);self.assertFalse(p.status.ApplyPermit)
        p.set('HomeSensor',True);p.set('WorkSensor',False);p.scan();self.assertTrue(p.status.Home);self.assertFalse(p.status.BackValve)
    def test_contradictions_and_permission_loss_disable_coils(self):
        for mode in ['sensors','requests','permit','pad','printing']:
            p=ready();p.set('HMI_CMD.WorkRequest',True);p.scan()
            if mode=='sensors':p.set('WorkSensor',True)
            if mode=='requests':p.set('HMI_CMD.HomeRequest',True)
            if mode=='permit':p.set('MachinePermit',False)
            if mode=='pad':p.set('PadHome',False)
            if mode=='printing':p.set('Printing',True)
            p.scan();self.assertTrue(p.status.Fault,mode);self.assertFalse(p.status.ForwardValve);self.assertFalse(p.status.BackValve)
    def test_timeout_and_stale_request_do_not_restart(self):
        p=ready();p.set('HMI_CMD.WorkRequest',True);p.scan()
        for _ in range(7):p.scan(100)
        self.assertEqual(p.diag.FaultCode,7)
        p.set('HMI_CMD.Reset',True);p.scan();self.assertTrue(p.status.Fault)
        p.set('HMI_CMD.WorkRequest',False);p.scan();p.set('HMI_CMD.Reset',False);p.scan();self.assertFalse(p.status.Moving)
    def test_disabled_axis_never_energizes(self):
        p=Positioner();p.set('HMI_CMD.WorkRequest',True);p.scan();self.assertFalse(p.status.Moving);self.assertTrue(p.status.ApplyPermit)
if __name__=='__main__':unittest.main(verbosity=2)
