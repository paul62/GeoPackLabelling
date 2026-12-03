namespace PackLabelling.WinForms;

internal sealed partial class ServicePage : UserControl
{
    public ServicePage() => InitializeComponent();

    internal Label ServiceState => _serviceState;
    internal RoundedButton StartService => _startService;
    internal RoundedButton PlcExchange => _plcExchange;
    internal RoundedButton ApplicatorJournals => _applicatorJournals;
    internal RoundedButton PlcDb => _plcDb;
    internal TableLayoutPanel ServiceList => _serviceList;
    internal LineSignalsPanel WinderService => _winderService;
    internal LineSignalsPanel PalletizerService => _palletizerService;
    internal ServiceEquipmentCard RollApplicator => _applicator1;
    internal ServiceEquipmentCard PalletSide1Applicator => _applicator2;
    internal ServiceEquipmentCard PalletSide2Applicator => _applicator3;
}
