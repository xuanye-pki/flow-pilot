import type { components } from '../../infrastructure/http/generated/schema';

type Schemas = components['schemas'];

export type WorkflowSchemas = Schemas;
export type WorkflowFormula = Schemas['WorkflowFormula'];
export type WorkflowEquation = Schemas['WorkflowEquation'];
export type WorkflowNodeSchema = Schemas['WorkflowNode'];
export type WorkflowPortReference = Schemas['WorkflowPortReference'];
export type WorkflowDraftSchema = Schemas['WorkflowDraft'];
export type WorkflowIssue = Schemas['WorkflowIssue'];
export type WorkflowRevisionSummary = Schemas['WorkflowRevisionSummary'];
export type WorkflowRevision = Schemas['WorkflowRevision'];
export type WorkflowMethodRevisionSummary = Schemas['WavelengthScanMethodRevisionSummary'];
export type PublishedProcessingConfigSummary = Schemas['PublishedProcessingConfigSummary'];
export type WorkflowRun = Schemas['WorkflowRun'];
export type WorkflowRunSummary = Schemas['WorkflowRunSummary'];
export type WorkflowScanTarget = Schemas['WorkflowScanTarget'];
export type WorkflowColourResult = Schemas['ColourIntensityCalculation'];
export type WorkflowRegistrationRecord = Schemas['WorkflowRegistrationRecord'];
export type WorkflowRunWait = Schemas['WorkflowRunWait'];
export type WorkflowSampleInputSubmission = Schemas['WorkflowSampleInputSubmission'];
export type WorkflowFormulaTrace = Schemas['WorkflowFormulaTrace'];
export type WorkflowExecutionFormulaTrace = Schemas['WorkflowExecutionFormulaTrace'];
export type WorkflowRegisteredStep = Schemas['WorkflowRegisteredStep'];
