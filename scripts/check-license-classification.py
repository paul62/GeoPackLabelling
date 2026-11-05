"""Checks the publication guard's license-file classification without restoring packages."""
import importlib.util
from pathlib import Path
import unittest

spec=importlib.util.spec_from_file_location('license_inventory',Path(__file__).with_name('collect-licenses.py'))
module=importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)

class LicenseClassificationChecks(unittest.TestCase):
    def test_wrapped_mit(self):
        self.assertEqual(module.classify_license('MIT License\r\nPermission is hereby granted,\r\n    free of charge', 'opcfoundation.netstandard.opc.ua.client', '1.5.378.182'),'MIT')

    def test_mit_title_alone_is_insufficient(self):
        self.assertEqual(module.classify_license('MIT License: see separate commercial restrictions','unknown','1.0'),'')

    def test_reviewed_sni_is_closed_and_version_specific(self):
        # A fixture for the exact reviewed clauses, not a replacement for the upstream license file.
        text='''MICROSOFT SOFTWARE LICENSE TERMS
MICROSOFT.DATA.SQLCLIENT.SNI LIBRARY
You may copy and distribute the object code form of the software.
use the Distributable Code in your applications and not as a standalone distribution;
require distributors and external end users to agree to terms that protect it at least as much as this agreement;
indemnify, defend, and hold harmless Microsoft
An "Excluded License"
The software is licensed, not sold.
LIMITATION ON AND EXCLUSION OF REMEDIES AND DAMAGES.'''
        identity='microsoft.data.sqlclient.sni.runtime'
        license=module.classify_license(text,identity,'7.1.0')
        self.assertEqual(license,'LicenseRef-Microsoft-SNI-7.1.0')
        self.assertNotIn(license,module.OPEN)
        self.assertEqual(module.classify_license(text,identity,'7.1.1'),'')
        self.assertEqual(module.classify_license(text,'unknown','7.1.0'),'')
        self.assertEqual(module.classify_license(text.replace('You may copy and distribute the object code form of the software.',''),identity,'7.1.0'),'')

if __name__=='__main__':unittest.main()
