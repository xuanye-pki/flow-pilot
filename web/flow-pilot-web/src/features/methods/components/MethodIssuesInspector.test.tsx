import { describe, expect, it } from 'vitest';
import { methodIssueAnchor, resolveMethodIssueTarget } from './MethodIssuesInspector';

describe('method issue anchors', () => {
  it('binds actual server issue paths to stable row, column or step IDs from the validated generation', () => {
    const sample = { rows: [{ id: 'r1' }, { id: 'r2' }], columns: [{ id: 'c1' }] };
    const processing = { preProcessChain: [{ id: 's1' }], postProcessChain: [{ id: 's2' }] };
    expect(resolveMethodIssueTarget('configuration.sampleTemplate.rows[1].values.c1', sample, processing))
      .toEqual({ kind: 'row', id: 'r2', field: 'values.c1' });
    expect(resolveMethodIssueTarget('configuration.sampleTemplate.columns[0].name', sample, processing))
      .toEqual({ kind: 'column', id: 'c1', field: 'name' });
    expect(resolveMethodIssueTarget('configuration.processing.postProcessChain[0].parameters', sample, processing))
      .toEqual({ kind: 'step', id: 's2', field: 'parameters' });
    expect(resolveMethodIssueTarget('configuration.processing.preProcessChain[9].name', sample, processing)).toBeUndefined();
    expect(resolveMethodIssueTarget('folderId', sample, processing)).toBeUndefined();
  });

  it('resolves Format Table display column and replicatesPerSample server paths safely', () => {
    const sample = {
      rows: [{ id: 'r1' }],
      columns: [{ id: 'c1' }],
      display: {
        columns: [
          { columnId: 'sampleId' },
          { columnId: 'factor' },
          { columnId: '  ' },
        ],
      },
    };
    const processing = { preProcessChain: [], postProcessChain: [] };

    expect(resolveMethodIssueTarget('configuration.sampleTemplate.replicatesPerSample', sample, processing))
      .toEqual({ kind: 'replicates', id: 'replicatesPerSample', field: 'replicatesPerSample' });
    expect(resolveMethodIssueTarget('configuration.sampleTemplate.replicatesPerSample', undefined, undefined))
      .toEqual({ kind: 'replicates', id: 'replicatesPerSample', field: 'replicatesPerSample' });

    expect(resolveMethodIssueTarget('configuration.sampleTemplate.display.columns[1].digits', sample, processing))
      .toEqual({ kind: 'displayColumn', id: 'factor', field: 'digits' });
    expect(resolveMethodIssueTarget('configuration.sampleTemplate.display.columns[0].hidden', sample, processing))
      .toEqual({ kind: 'displayColumn', id: 'sampleId', field: 'hidden' });
    expect(resolveMethodIssueTarget('configuration.sampleTemplate.display.columns[1]', sample, processing))
      .toEqual({ kind: 'displayColumn', id: 'factor', field: 'columnId' });

    expect(resolveMethodIssueTarget('configuration.sampleTemplate.display.columns[9].digits', sample, processing))
      .toBeUndefined();
    expect(resolveMethodIssueTarget('configuration.sampleTemplate.display.columns[2].columnId', sample, processing))
      .toBeUndefined();
    expect(resolveMethodIssueTarget('configuration.sampleTemplate.display.columns[0].digits', { rows: [], columns: [] }, processing))
      .toBeUndefined();
  });

  it('addresses the same row or processing step after reorder but separates field and entity kinds', () => {
    const row = { kind: 'row', id: 'row-uuid', field: 'factor' } as const;
    const step = { kind: 'step', id: 'step-uuid', field: 'width' } as const;
    expect(methodIssueAnchor({ path: 'rows[0].factor', target: row })).toBe(
      methodIssueAnchor({ path: 'rows[4].factor', target: row }),
    );
    expect(methodIssueAnchor({ path: 'preProcessChain[1].width', target: step })).toBe(
      methodIssueAnchor({ path: 'preProcessChain[7].width', target: step }),
    );
    expect(methodIssueAnchor({ path: 'rows[0].factor', target: row })).not.toBe(
      methodIssueAnchor({ path: 'preProcessChain[0].factor', target: { ...row, kind: 'step' } }),
    );
    expect(methodIssueAnchor({ path: 'rows[0].factor', target: row })).not.toBe(
      methodIssueAnchor({ path: 'rows[0].factor', target: { ...row, field: 'sampleId' } }),
    );
    expect(methodIssueAnchor({ path: 'startWavelengthNm' })).toBe('startWavelengthNm');
  });
});
