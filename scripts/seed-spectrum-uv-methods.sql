-- PostgreSQL 17, Flow Pilot migrations through 0034. Run the whole UTF-8 script
-- after migration, before normal use.
-- Spectrum UV: src/schemas/methodSchema.ts and src/store/seeds/methodSeeds.ts (101-107).
-- Three root branches. Folder names cannot contain '/', so USP / EP becomes USP & EP.
-- Editable examples only. No signatures, approvals, favorites or measured results.
-- Only fields supported by the draft contracts are included. Equation text is retained,
-- not Spectrum UV's conditional formatting. Review formulas and settings before use.
-- Configuration and p1 revisions were generated together by Methods.CreateAsync.
-- Regenerate the revision through Methods if editing a processing chain.
-- Replays skip existing request IDs, even after edits. Folder conflicts abort the batch.
-- Use a single-quoted block so HeidiSQL keeps internal semicolons in one statement.
DO '
DECLARE
    item record;
    new_id uuid;
    code text;
    request_body jsonb;
    created integer := 0;
BEGIN
    LOCK TABLE methods.method_folders, methods.wavelength_scan_methods IN SHARE ROW EXCLUSIVE MODE;
    FOR item IN SELECT * FROM (VALUES
        (''88469f8b-6a70-4c85-b1e7-000000000001''::uuid, NULL::uuid, ''QC Routine''),
        (''88469f8b-6a70-4c85-b1e7-000000000002''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000001''::uuid, ''Pharmacopoeia (USP & EP)''),
        (''88469f8b-6a70-4c85-b1e7-000000000003''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000002''::uuid, ''API Identification''),
        (''88469f8b-6a70-4c85-b1e7-000000000004''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000002''::uuid, ''Photometric Validation''),
        (''88469f8b-6a70-4c85-b1e7-000000000005''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000001''::uuid, ''In-Process Control''),
        (''88469f8b-6a70-4c85-b1e7-000000000006''::uuid, NULL::uuid, ''Nucleic Acid & Protein''),
        (''88469f8b-6a70-4c85-b1e7-000000000007''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000006''::uuid, ''Nucleic Acids''),
        (''88469f8b-6a70-4c85-b1e7-000000000008''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000007''::uuid, ''dsDNA & Purity''),
        (''88469f8b-6a70-4c85-b1e7-000000000009''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000007''::uuid, ''Oligo & Melting (Tm)''),
        (''88469f8b-6a70-4c85-b1e7-000000000010''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000006''::uuid, ''Protein Assays''),
        (''88469f8b-6a70-4c85-b1e7-000000000011''::uuid, NULL::uuid, ''Stability & R&D''),
        (''88469f8b-6a70-4c85-b1e7-000000000012''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000011''::uuid, ''Enzyme Kinetics''),
        (''88469f8b-6a70-4c85-b1e7-000000000013''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000011''::uuid, ''Forced Degradation'')
    ) AS folders(id, parent_id, title)
    LOOP
        INSERT INTO methods.method_folders (folder_id, parent_folder_id, name)
        VALUES (item.id, item.parent_id, item.title)
        ON CONFLICT (folder_id) DO NOTHING;
        IF NOT EXISTS (SELECT FROM methods.method_folders
                       WHERE folder_id = item.id AND name = item.title
                         AND parent_folder_id IS NOT DISTINCT FROM item.parent_id) THEN
            RAISE EXCEPTION ''Spectrum UV folder changed: %'', item.title;
        END IF;
    END LOOP;

    FOR item IN SELECT * FROM (VALUES
        (''ab34d615-ade1-427c-9d74-000000000001''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000008''::uuid,
         ''DNA_Purity_260_280'',
         ''Nucleic acid 200-400 nm full scan with 260 nm peak height quantification and A260/A280 ratio'',
         ''p1-43da422814368dad0bf0ad674badb1f6a3e1d75221a57d0944a4414104cd2904'',
         ''{
            "sop": {"title": "SOP-UV-042 Nucleic Acid Concentration & Purity Assay (Rev 3.1)"},
            "quant": {"signalEndNm": "265", "basePoint1Nm": "230", "basePoint2Nm": "320", "baselineMode": "TwoPoint", "ordinateMode": "PeakHeight", "componentName": "dsDNA", "signalStartNm": "255", "concentrationUnit": "ng/µL"},
            "methodType": "ScanningQuant",
            "processing": {"preProcessChain": [{"id": "ab34d615-ade1-427c-9d74-000000000110", "name": "Smooth", "type": "Smooth", "enabled": true, "dependsOn": [], "parameters": {"end": "400", "start": "200", "width": "9", "overRange": "false", "smoothType": "SavitzkyGolay"}}, {"id": "ab34d615-ade1-427c-9d74-000000000111", "name": "Derivative", "type": "Derivative", "enabled": false, "dependsOn": [], "parameters": {"order": "1", "width": "9"}}], "postProcessChain": [{"id": "ab34d615-ade1-427c-9d74-000000000112", "name": "Purity Ratio (A260/A280)", "type": "Equation", "enabled": true, "equation": {"kind": "Formula", "text": "Yval([All], 260) / Yval([All], 280)", "operands": [{"name": "All", "unit": null, "scope": "All", "shape": "NumericSeries", "isResult": false}]}, "dependsOn": [], "parameters": {"variableName": "Purity_260_280"}}]},
            "accessories": {"linearCellChanger": {"enabled": true, "slotCount": 8, "autozeroCell": 1, "enabledSlots": [1, 2, 3, 4, 5, 6, 7, 8], "autozeroEveryCell": true}},
            "acquisition": {"intervalNm": 1, "speedNmPerMin": 480, "endWavelengthNm": 400, "startWavelengthNm": 200},
            "calibration": {"type": "MultiStandard", "slope": "1", "factor": "50", "checkR2": true, "r2Limit": "0.995", "curveType": "Linear", "forceZero": false, "intercept": "0", "recalDays": 7, "standards": [{"rowId": "ab34d615-ade1-427c-9d74-000000000101", "excluded": false, "response": null}, {"rowId": "ab34d615-ade1-427c-9d74-000000000102", "excluded": false, "response": null}, {"rowId": "ab34d615-ade1-427c-9d74-000000000103", "excluded": false, "response": null}], "standardLevel": null, "controlTolerance": "10", "standardTolerance": "5", "allowExtrapolation": false, "forceRecalibration": true, "checkControlTolerance": true, "checkStandardTolerance": true},
            "outputOptions": {"sigFigs": 4, "saveToDb": true, "printFreq": "WhenTaskCompleted", "decimalPlaces": 4, "precisionMode": "Decimal", "reportTemplate": "Standard_Quant_Report_v2", "linearInterpolation": true},
            "schemaVersion": 1,
            "sampleTemplate": {"rows": [{"id": "ab34d615-ade1-427c-9d74-000000000100", "cell": 1, "type": "Blank", "factor": "1", "values": {}, "groupId": null, "comments": "TE buffer blank", "sampleId": "Blank_TE", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000101", "cell": 2, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 1", "sampleId": "STD_10", "description": null, "concentration": "10.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000102", "cell": 3, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 2", "sampleId": "STD_50", "description": null, "concentration": "50.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000103", "cell": 4, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 3", "sampleId": "STD_100", "description": null, "concentration": "100.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000104", "cell": 5, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12A", "sampleId": "Sample_1", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000105", "cell": 6, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12B", "sampleId": "Sample_2", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000106", "cell": 7, "type": "Control", "factor": "1", "values": {}, "groupId": null, "comments": "Mid-level QC check", "sampleId": "Control_QC", "description": null, "concentration": "50.0"}], "columns": []},
            "instrumentModel": "Lambda 365+",
            "analyticalWavelengthNm": 255
         }''::jsonb),
        (''ab34d615-ade1-427c-9d74-000000000002''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000010''::uuid,
         ''Protein_BCA_562'',
         ''BCA assay 562 nm fixed-wavelength protein quantification'',
         ''p1-4584344a1fc88fbdd24f0a401f761186327c3bf073b89816e55a8d6f1a53070b'',
         ''{
            "sop": {"title": "SOP-UV-042 Nucleic Acid Concentration & Purity Assay (Rev 3.1)"},
            "quant": {"baselineMode": "OnePoint", "ordinateMode": "Wavelength", "componentName": "BSA Protein", "concentrationUnit": "mg/mL", "signalEndWavelengthId": null, "basePoint1WavelengthId": "ab34d615-ade1-427c-9d74-000000000021", "basePoint2WavelengthId": null},
            "methodType": "WavelengthQuant",
            "processing": {"preProcessChain": [], "postProcessChain": [{"id": "ab34d615-ade1-427c-9d74-000000000212", "name": "Corrected Absorbance", "type": "Equation", "enabled": true, "equation": {"kind": "Formula", "text": "Yval([All], 562) - Yval([All], 650)", "operands": [{"name": "All", "unit": null, "scope": "All", "shape": "NumericSeries", "isResult": false}]}, "dependsOn": [], "parameters": {"variableName": "Abs_Corr"}}]},
            "accessories": {"linearCellChanger": {"enabled": true, "slotCount": 8, "autozeroCell": 1, "enabledSlots": [1, 2, 3, 4, 5, 6, 7, 8], "autozeroEveryCell": true}},
            "calibration": {"type": "MultiStandard", "slope": "1", "factor": "1", "checkR2": true, "r2Limit": "0.998", "curveType": "Quadratic", "forceZero": false, "intercept": "0", "recalDays": 1, "standards": [{"rowId": "ab34d615-ade1-427c-9d74-000000000201", "excluded": false, "response": null}, {"rowId": "ab34d615-ade1-427c-9d74-000000000202", "excluded": false, "response": null}, {"rowId": "ab34d615-ade1-427c-9d74-000000000203", "excluded": false, "response": null}], "standardLevel": null, "controlTolerance": "5", "standardTolerance": "3", "allowExtrapolation": false, "forceRecalibration": true, "checkControlTolerance": true, "checkStandardTolerance": true},
            "wavelengths": [{"id": "ab34d615-ade1-427c-9d74-000000000020", "wavelengthNm": 562}, {"id": "ab34d615-ade1-427c-9d74-000000000021", "wavelengthNm": 650}],
            "outputOptions": {"sigFigs": 4, "saveToDb": true, "printFreq": "WhenTaskCompleted", "decimalPlaces": 4, "precisionMode": "Decimal", "reportTemplate": "Standard_Quant_Report_v2", "linearInterpolation": true},
            "schemaVersion": 1,
            "sampleTemplate": {"rows": [{"id": "ab34d615-ade1-427c-9d74-000000000200", "cell": 1, "type": "Blank", "factor": "1", "values": {}, "groupId": null, "comments": "TE buffer blank", "sampleId": "Blank_TE", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000201", "cell": 2, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 1", "sampleId": "STD_10", "description": null, "concentration": "10.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000202", "cell": 3, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 2", "sampleId": "STD_50", "description": null, "concentration": "50.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000203", "cell": 4, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 3", "sampleId": "STD_100", "description": null, "concentration": "100.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000204", "cell": 5, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12A", "sampleId": "Sample_1", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000205", "cell": 6, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12B", "sampleId": "Sample_2", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000206", "cell": 7, "type": "Control", "factor": "1", "values": {}, "groupId": null, "comments": "Mid-level QC check", "sampleId": "Control_QC", "description": null, "concentration": "50.0"}], "columns": []},
            "instrumentModel": "Lambda 365+",
            "analyticalWavelengthId": "ab34d615-ade1-427c-9d74-000000000020"
         }''::jsonb),
        (''ab34d615-ade1-427c-9d74-000000000003''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000003''::uuid,
         ''Pharma_API_UVScan'',
         ''Active pharmaceutical ingredient 190-600 nm pharmacopoeia identification scan'',
         ''p1-e1b40d6a3b51a117ae4f6af7bc6514aa1db34a19af97ecc56f886b580683d98b'',
         ''{
            "sop": {"title": "SOP-UV-042 Nucleic Acid Concentration & Purity Assay (Rev 3.1)"},
            "methodType": "Scan",
            "processing": {"preProcessChain": [{"id": "ab34d615-ade1-427c-9d74-000000000310", "name": "Smooth", "type": "Smooth", "enabled": true, "dependsOn": [], "parameters": {"end": "600", "start": "190", "width": "9", "overRange": "false", "smoothType": "SavitzkyGolay"}}, {"id": "ab34d615-ade1-427c-9d74-000000000311", "name": "Peak Table", "type": "PeakTable", "enabled": true, "dependsOn": [], "parameters": {"end": "600", "bases": "false", "peaks": "true", "start": "190", "topCount": "5", "xDecimals": "1", "yDecimals": "4", "thresholdA": "0.15", "thresholdT": "1", "refinePosition": "true"}}], "postProcessChain": []},
            "accessories": {"linearCellChanger": {"enabled": true, "slotCount": 8, "autozeroCell": 1, "enabledSlots": [1, 2, 3, 4, 5, 6, 7, 8], "autozeroEveryCell": true}},
            "outputOptions": {"sigFigs": 4, "saveToDb": true, "printFreq": "WhenTaskCompleted", "decimalPlaces": 4, "precisionMode": "Decimal", "reportTemplate": "Standard_Quant_Report_v2", "linearInterpolation": true},
            "schemaVersion": 1,
            "sampleTemplate": {"rows": [{"id": "ab34d615-ade1-427c-9d74-000000000300", "cell": 1, "type": "Blank", "factor": "1", "values": {}, "groupId": null, "comments": "TE buffer blank", "sampleId": "Blank_TE", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000301", "cell": 2, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 1", "sampleId": "STD_10", "description": null, "concentration": "10.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000302", "cell": 3, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 2", "sampleId": "STD_50", "description": null, "concentration": "50.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000303", "cell": 4, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 3", "sampleId": "STD_100", "description": null, "concentration": "100.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000304", "cell": 5, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12A", "sampleId": "Sample_1", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000305", "cell": 6, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12B", "sampleId": "Sample_2", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000306", "cell": 7, "type": "Control", "factor": "1", "values": {}, "groupId": null, "comments": "Mid-level QC check", "sampleId": "Control_QC", "description": null, "concentration": "50.0"}], "columns": []},
            "use100Baseline": true,
            "instrumentModel": "Lambda 365",
            "baselineCorrection": {"expireTime": 8, "expireUnit": "hours", "neverExpire": false, "collectionType": "AlwaysTaskStart"},
            "referenceAcquisition": {"intervalNm": 0.5, "speedNmPerMin": 240, "uvLampEnabled": true, "endWavelengthNm": 600, "measurementMode": "Absorbance", "slitBandwidthNm": 1, "startWavelengthNm": 190, "visibleLampEnabled": true, "lampSwitchWavelengthNm": 319.2}
         }''::jsonb),
        (''ab34d615-ade1-427c-9d74-000000000004''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000012''::uuid,
         ''Enzyme_Kinetics_340nm'',
         ''NADH 340 nm enzyme kinetics 10-minute continuous monitoring with slope calculation'',
         ''p1-2bc9f24a7f4ac180dad67094baeea63e6b6df81df88667176588e76cfe4c98af'',
         ''{
            "sop": {"title": "SOP-UV-042 Nucleic Acid Concentration & Purity Assay (Rev 3.1)"},
            "rate": {"mode": "Slope", "endSeconds": 60, "startSeconds": 0},
            "methodType": "TimeDrive",
            "processing": {"preProcessChain": [{"id": "ab34d615-ade1-427c-9d74-000000000410", "name": "Smooth", "type": "Smooth", "enabled": true, "dependsOn": [], "parameters": {"end": "600", "start": "0", "width": "9", "overRange": "false", "smoothType": "SavitzkyGolay"}}], "postProcessChain": []},
            "accessories": {"linearCellChanger": {"enabled": true, "slotCount": 8, "autozeroCell": 1, "enabledSlots": [1, 2, 3, 4, 5, 6, 7, 8], "autozeroEveryCell": true}},
            "wavelengthNm": 340,
            "outputOptions": {"sigFigs": 4, "saveToDb": true, "printFreq": "WhenTaskCompleted", "decimalPlaces": 4, "precisionMode": "Decimal", "reportTemplate": "Standard_Quant_Report_v2", "linearInterpolation": true},
            "schemaVersion": 1,
            "sampleTemplate": {"rows": [{"id": "ab34d615-ade1-427c-9d74-000000000400", "cell": 1, "type": "Blank", "factor": "1", "values": {}, "groupId": null, "comments": "TE buffer blank", "sampleId": "Blank_TE", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000401", "cell": 2, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 1", "sampleId": "STD_10", "description": null, "concentration": "10.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000402", "cell": 3, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 2", "sampleId": "STD_50", "description": null, "concentration": "50.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000403", "cell": 4, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 3", "sampleId": "STD_100", "description": null, "concentration": "100.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000404", "cell": 5, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12A", "sampleId": "Sample_1", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000405", "cell": 6, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12B", "sampleId": "Sample_2", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000406", "cell": 7, "type": "Control", "factor": "1", "values": {}, "groupId": null, "comments": "Mid-level QC check", "sampleId": "Control_QC", "description": null, "concentration": "50.0"}], "columns": []},
            "durationSeconds": 600,
            "instrumentModel": "Lambda 35 Peak",
            "intervalSeconds": 10,
            "responseSeconds": 0.5,
            "durationDisplayUnit": "s"
         }''::jsonb),
        (''ab34d615-ade1-427c-9d74-000000000005''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000009''::uuid,
         ''Oligo_Tm_Ramp_260'',
         ''25°C to 95°C thermal ramp nucleic acid denaturation profile (Tm analysis)'',
         ''p1-e859d9c7ca2b89e53a11974f99801bac53a00c08bb4affa8e1d7a447cde5ad50'',
         ''{
            "sop": {"title": "SOP-UV-042 Nucleic Acid Concentration & Purity Assay (Rev 3.1)"},
            "ramp": [{"id": "ab34d615-ade1-427c-9d74-000000000050", "cycles": 1, "holdSeconds": 0, "waitSeconds": 0, "rampRateCPerMin": 1, "startTemperatureC": 25, "targetTemperatureC": 95, "intervalTemperatureC": 1, "toleranceTemperatureC": 0.2}],
            "methodType": "ThermalDenaturation",
            "processing": {"preProcessChain": [{"id": "ab34d615-ade1-427c-9d74-000000000510", "name": "Smooth", "type": "Smooth", "enabled": true, "dependsOn": [], "parameters": {"end": "95", "start": "25", "width": "9", "overRange": "false", "smoothType": "SavitzkyGolay"}}, {"id": "ab34d615-ade1-427c-9d74-000000000511", "name": "Derivative", "type": "Derivative", "enabled": true, "dependsOn": [], "parameters": {"order": "1", "width": "9"}}], "postProcessChain": []},
            "accessories": {"peltier": {"kind": "PTCK", "ptck": {"monitor": "Block", "predicted": false, "correction": null, "errorRangeC": 0.5, "displayBlock": false, "displayProbe1": false, "displayProbe2": false}, "enabled": true, "routine": null, "description": null, "targetTemperatureC": 95}, "linearCellChanger": {"enabled": true, "slotCount": 1, "autozeroCell": 1, "enabledSlots": [1], "autozeroEveryCell": true}},
            "wavelengthNm": 260,
            "outputOptions": {"sigFigs": 4, "saveToDb": true, "printFreq": "WhenTaskCompleted", "decimalPlaces": 4, "precisionMode": "Decimal", "reportTemplate": "Standard_Quant_Report_v2", "linearInterpolation": true},
            "schemaVersion": 1,
            "sampleTemplate": {"rows": [{"id": "ab34d615-ade1-427c-9d74-000000000500", "cell": 1, "type": "Blank", "factor": "1", "values": {}, "groupId": null, "comments": "TE buffer blank", "sampleId": "Blank_TE", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000501", "cell": 1, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 1", "sampleId": "STD_10", "description": null, "concentration": "10.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000502", "cell": 1, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 2", "sampleId": "STD_50", "description": null, "concentration": "50.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000503", "cell": 1, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 3", "sampleId": "STD_100", "description": null, "concentration": "100.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000504", "cell": 1, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12A", "sampleId": "Sample_1", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000505", "cell": 1, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12B", "sampleId": "Sample_2", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000506", "cell": 1, "type": "Control", "factor": "1", "values": {}, "groupId": null, "comments": "Mid-level QC check", "sampleId": "Control_QC", "description": null, "concentration": "50.0"}], "columns": []},
            "instrumentModel": "Lambda 365+"
         }''::jsonb),
        (''ab34d615-ade1-427c-9d74-000000000006''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000004''::uuid,
         ''USP_857_Photometric_Accuracy_Potassium_Dichromate_Validation_235_257_313_350nm_SiteB'',
         ''Compendial USP <857> multi-wavelength photometric accuracy and linearity qualification using certified potassium dichromate reference standards'',
         ''p1-a815e3300c9ed722cc20d6cb637f99abdfd5f0f6186f206df86ef150b5b5d72d'',
         ''{
            "sop": {"title": "SOP-UV-042 Nucleic Acid Concentration & Purity Assay (Rev 3.1)"},
            "methodType": "WavelengthProgram",
            "processing": {"preProcessChain": [{"id": "ab34d615-ade1-427c-9d74-000000000612", "name": "Absorbance Drift Check", "type": "Equation", "enabled": true, "equation": {"kind": "Formula", "text": "Yval([All], 350) - 0.858", "operands": [{"name": "All", "unit": null, "scope": "All", "shape": "NumericSeries", "isResult": false}]}, "dependsOn": [], "parameters": {"variableName": "Drift_350"}}], "postProcessChain": []},
            "accessories": {"linearCellChanger": {"enabled": true, "slotCount": 8, "autozeroCell": 1, "enabledSlots": [1, 2, 3, 4, 5, 6, 7, 8], "autozeroEveryCell": true}},
            "wavelengths": [{"id": "ab34d615-ade1-427c-9d74-000000000060", "wavelengthNm": 235}, {"id": "ab34d615-ade1-427c-9d74-000000000061", "wavelengthNm": 257}, {"id": "ab34d615-ade1-427c-9d74-000000000062", "wavelengthNm": 313}, {"id": "ab34d615-ade1-427c-9d74-000000000063", "wavelengthNm": 350}],
            "outputOptions": {"sigFigs": 4, "saveToDb": true, "printFreq": "WhenTaskCompleted", "decimalPlaces": 4, "precisionMode": "Decimal", "reportTemplate": "Standard_Quant_Report_v2", "linearInterpolation": true},
            "schemaVersion": 1,
            "sampleTemplate": {"rows": [{"id": "ab34d615-ade1-427c-9d74-000000000600", "cell": 1, "type": "Blank", "factor": "1", "values": {}, "groupId": null, "comments": "TE buffer blank", "sampleId": "Blank_TE", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000601", "cell": 2, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 1", "sampleId": "STD_10", "description": null, "concentration": "10.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000602", "cell": 3, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 2", "sampleId": "STD_50", "description": null, "concentration": "50.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000603", "cell": 4, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 3", "sampleId": "STD_100", "description": null, "concentration": "100.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000604", "cell": 5, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12A", "sampleId": "Sample_1", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000605", "cell": 6, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12B", "sampleId": "Sample_2", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000606", "cell": 7, "type": "Control", "factor": "1", "values": {}, "groupId": null, "comments": "Mid-level QC check", "sampleId": "Control_QC", "description": null, "concentration": "50.0"}], "columns": []},
            "instrumentModel": "Lambda 365+"
         }''::jsonb),
        (''ab34d615-ade1-427c-9d74-000000000007''::uuid, ''88469f8b-6a70-4c85-b1e7-000000000005''::uuid,
         ''mAb_Monoclonal_Antibody_A280_Concentration_And_Turbidity_320nm_Correction_IPC_Release'',
         ''Biologics in-process release assay combining 280 nm absorbance quantification with 320 nm scattering baseline subtraction'',
         ''p1-26255d7f270686a09a7324e035c849cdac3ac4bd2b95788caf11e2004f9f50e9'',
         ''{
            "sop": {"title": "SOP-UV-042 Nucleic Acid Concentration & Purity Assay (Rev 3.1)"},
            "quant": {"signalEndNm": null, "basePoint1Nm": "320", "basePoint2Nm": null, "baselineMode": "OnePoint", "ordinateMode": "Wavelength", "componentName": "IgG1 mAb", "signalStartNm": "280", "concentrationUnit": "mg/mL"},
            "methodType": "ScanningQuant",
            "processing": {"preProcessChain": [{"id": "ab34d615-ade1-427c-9d74-000000000710", "name": "Smooth", "type": "Smooth", "enabled": true, "dependsOn": [], "parameters": {"end": "360", "start": "240", "width": "9", "overRange": "false", "smoothType": "SavitzkyGolay"}}, {"id": "ab34d615-ade1-427c-9d74-000000000711", "name": "Derivative", "type": "Derivative", "enabled": false, "dependsOn": [], "parameters": {"order": "1", "width": "9"}}], "postProcessChain": [{"id": "ab34d615-ade1-427c-9d74-000000000712", "name": "Purity Ratio (A260/A280)", "type": "Equation", "enabled": true, "equation": {"kind": "Formula", "text": "Yval([All], 260) / Yval([All], 280)", "operands": [{"name": "All", "unit": null, "scope": "All", "shape": "NumericSeries", "isResult": false}]}, "dependsOn": [], "parameters": {"variableName": "Purity_260_280"}}]},
            "accessories": {"linearCellChanger": {"enabled": true, "slotCount": 8, "autozeroCell": 1, "enabledSlots": [1, 2, 3, 4, 5, 6, 7, 8], "autozeroEveryCell": true}},
            "acquisition": {"intervalNm": 1, "speedNmPerMin": 480, "endWavelengthNm": 360, "startWavelengthNm": 240},
            "calibration": {"type": "Factor", "slope": "1", "factor": "1.42", "checkR2": true, "r2Limit": "0.999", "curveType": "Linear", "forceZero": true, "intercept": "0", "recalDays": 30, "standards": [{"rowId": "ab34d615-ade1-427c-9d74-000000000701", "excluded": false, "response": null}, {"rowId": "ab34d615-ade1-427c-9d74-000000000702", "excluded": false, "response": null}, {"rowId": "ab34d615-ade1-427c-9d74-000000000703", "excluded": false, "response": null}], "standardLevel": null, "controlTolerance": "5", "standardTolerance": "2.5", "allowExtrapolation": false, "forceRecalibration": false, "checkControlTolerance": true, "checkStandardTolerance": true},
            "outputOptions": {"sigFigs": 4, "saveToDb": true, "printFreq": "WhenTaskCompleted", "decimalPlaces": 4, "precisionMode": "Decimal", "reportTemplate": "Standard_Quant_Report_v2", "linearInterpolation": true},
            "schemaVersion": 1,
            "sampleTemplate": {"rows": [{"id": "ab34d615-ade1-427c-9d74-000000000700", "cell": 1, "type": "Blank", "factor": "1", "values": {}, "groupId": null, "comments": "TE buffer blank", "sampleId": "Blank_TE", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000701", "cell": 2, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 1", "sampleId": "STD_10", "description": null, "concentration": "10.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000702", "cell": 3, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 2", "sampleId": "STD_50", "description": null, "concentration": "50.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000703", "cell": 4, "type": "Standard", "factor": "1", "values": {}, "groupId": null, "comments": "Calibration level 3", "sampleId": "STD_100", "description": null, "concentration": "100.0"}, {"id": "ab34d615-ade1-427c-9d74-000000000704", "cell": 5, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12A", "sampleId": "Sample_1", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000705", "cell": 6, "type": "Sample", "factor": "2", "values": {}, "groupId": null, "comments": "Batch #2026-12B", "sampleId": "Sample_2", "description": null, "concentration": null}, {"id": "ab34d615-ade1-427c-9d74-000000000706", "cell": 7, "type": "Control", "factor": "1", "values": {}, "groupId": null, "comments": "Mid-level QC check", "sampleId": "Control_QC", "description": null, "concentration": "50.0"}], "columns": []},
            "instrumentModel": "Lambda 45",
            "analyticalWavelengthNm": 280
         }''::jsonb)
    ) AS drafts(request_id, folder_id, title, description, revision, config)
    LOOP
        IF EXISTS (SELECT FROM methods.wavelength_scan_methods WHERE create_request_id = item.request_id) THEN
            CONTINUE;
        END IF;
        IF EXISTS (SELECT FROM methods.wavelength_scan_methods
                   WHERE folder_id = item.folder_id AND lower(name) = lower(item.title)) THEN
            RAISE EXCEPTION ''Method already exists: %'', item.title;
        END IF;

        new_id := gen_random_uuid();
        code := nextval(''methods.wavelength_scan_method_code_seq'')::text;
        code := ''M-'' || lpad(code, greatest(3, length(code)), ''0'');
        request_body := jsonb_build_object(
            ''name'', item.title, ''description'', item.description,
            ''configuration'', item.config, ''folderId'', item.folder_id, ''actor'', NULL);

        INSERT INTO methods.wavelength_scan_methods (
            method_id, method_code, acquisition_type, method_type, name, description,
            draft_version, draft_configuration, processing_revision, folder_id,
            created_at_utc, updated_at_utc, create_request_id, create_request, create_response
        ) VALUES (
            new_id, code, NULL, item.config->>''methodType'', item.title, item.description,
            1, item.config, item.revision, item.folder_id, now(), now(), item.request_id, request_body,
            (request_body - ''actor'') || jsonb_build_object(
                ''methodId'', new_id, ''methodCode'', code, ''methodType'', item.config->>''methodType'',
                ''acquisitionType'', NULL, ''draftVersion'', 1, ''libraryVersion'', 1, ''methodVersion'', 1,
                ''processingRevision'', item.revision, ''createdAtUtc'', now(), ''updatedAtUtc'', now(),
                ''updatedBy'', NULL, ''lifecycleStatus'', ''draft'', ''hasUnpublishedChanges'', true,
                ''latestPublishedRevision'', NULL, ''revisions'', ''[]''::jsonb,
                ''effectiveLampSwitchWavelengthNm'', item.config #> ''{referenceAcquisition,lampSwitchWavelengthNm}'')
        );
        INSERT INTO methods.wavelength_scan_method_draft_versions (
            method_id, draft_version, name, description, draft_configuration, processing_revision, saved_at_utc
        ) VALUES (new_id, 1, item.title, item.description, item.config, item.revision, now());
        created := created + 1;
    END LOOP;
    RAISE NOTICE ''Spectrum UV: % new drafts, % already imported'', created, 7 - created;
END
';
