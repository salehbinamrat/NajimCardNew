import unittest
from pathlib import Path

ROOT=Path(__file__).resolve().parents[1]/'src'/'NajmCard.Desktop'

class RadiusPlusPrintOnlyContract(unittest.TestCase):
    def test_separate_route_and_existing_license_gate(self):
        main=(ROOT/'MainWindow.xaml.cs').read_text(encoding='utf-8')
        xaml=(ROOT/'MainWindow.xaml').read_text(encoding='utf-8')
        entry=main.split('private async Task<bool> AuthorizeRadiusPrintAsync()',1)[1].split('private async void Connect_Click',1)[0]
        self.assertIn('_licenseGate.Preview().Permitted',entry)
        self.assertNotIn('OnSuccessfulRouterLogin()',entry)
        self.assertNotIn('RouterOsClient.ConnectAsync',entry)
        self.assertIn('RadiusPrint_Click',xaml)
        dialog=(ROOT/'Views'/'RadiusPlusPrintWindow.cs').read_text(encoding='utf-8')
        for forbidden in ('SaveBatch(', 'SavePreparedBatch(', 'BeginSend(', 'FinishSend(', 'RouterGateway', 'RouterOsClient', 'VoucherGenerator'):
            self.assertNotIn(forbidden,dialog)
        self.assertIn('RadiusPlusPrintImport.Read',dialog)
        self.assertIn('PrintingView.MakeDocument',dialog)
        self.assertIn('if(!await _authorize())',dialog)
