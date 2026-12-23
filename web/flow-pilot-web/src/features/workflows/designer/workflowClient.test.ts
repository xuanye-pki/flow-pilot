import { expect, it } from 'vitest';
import { createApiClient } from '../../../infrastructure/http/client';
import { createWorkflowClient } from './workflowClient';
import { chiantiDefinition } from './workflowSchema';

it('round-trips inline steps and keeps server diagnostic spans', async () => {
  const config = {
    spectrumName: 'S',
    numericVariables: [{ name: 'PathLength', type: 'number', unit: 'mm' }],
    steps: [{ name: 'A', expression: ' YVal(419) ', unit: null, registerResult: true }],
  };
  const definition = {
    ...chiantiDefinition,
    nodes: chiantiDefinition.nodes.map(node => node.typeId === 'processing.scientific' ? { ...node, config } : node),
  };
  const issue = {
    code: 'NotSampled', message: 'Not a sampled point', nodeId: 'colour', stepNumber: 1, field: 'expression', start: 6, length: 3,
  };
  const client = createWorkflowClient(createApiClient({
    fetchImpl: async (input) => {
      const request = new Request(input);
      if (request.method === 'POST') {
        return Response.json({ code: 'InvalidWorkflowDefinition', issues: [issue] }, { status: 400 });
      }
      if (request.method === 'PUT') expect((await request.json()).definition).toEqual(definition);
      return Response.json({ definition, version: 1, positions: {}, latestRevision: null });
    },
  }));
  const draft = await client.getDraft();
  expect((await client.saveDraft(draft, 1)).definition).toEqual(definition);
  await expect(client.validate(draft.definition)).rejects.toMatchObject({ issues: [issue] });
});
