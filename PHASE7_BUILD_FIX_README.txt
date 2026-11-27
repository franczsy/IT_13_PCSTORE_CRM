PC Store CRM Phase 7 - WinForms compile fix

Fixed: removed obsolete button1_Click event binding from PrintConnect.WinForms/OrderForm.Designer.cs.
The newer OrderForm.cs creates a separate modern interface and wires Create order to CreateOrderAsync directly; InitializeComponent() is not called. This legacy binding pointed to a non-existent method and caused error CS0103, preventing PrintConnect.WinForms.exe from building.

Keep your existing LocalDB databases. This ZIP contains no migration or seed changes.

Setup:
1. Stop debugging and close Visual Studio.
2. Extract into a new folder (do not merge with the old version).
3. Open PrintConnectCRM.slnx and choose Build -> Rebuild Solution.
4. Start Printcconnect.api, then PrintConnect.WinForms.

Note: This build fix was checked against source code, not compiled on Windows; report any new build error if one appears.
