import { mkdirSync, readFileSync, writeFileSync, existsSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const scriptDir = dirname(fileURLToPath(import.meta.url));
const webRoot = resolve(scriptDir, '..');
const inputPath = resolve(webRoot, 'contracts/openapi.json');
const outputPath = resolve(webRoot, 'src/infrastructure/http/generated/schema.d.ts');
const checkOnly = process.argv.includes('--check');

function escapePropKey(key) {
  return /^[A-Za-z_$][A-Za-z0-9_$]*$/.test(key) ? key : JSON.stringify(key);
}

function refToTs(ref) {
  const prefix = '#/components/schemas/';
  if (typeof ref === 'string' && ref.startsWith(prefix)) {
    const name = ref.slice(prefix.length);
    return `components["schemas"][${JSON.stringify(name)}]`;
  }
  return 'unknown';
}

function renderLiteral(value) {
  return JSON.stringify(value);
}

function schemaToTs(schema, indent = 0) {
  if (!schema || typeof schema !== 'object') {
    return 'unknown';
  }

  if (schema.$ref) {
    return refToTs(schema.$ref);
  }

  if ('const' in schema) {
    return renderLiteral(schema.const);
  }

  if (Array.isArray(schema.enum) && schema.enum.length > 0) {
    return schema.enum.map(renderLiteral).join(' | ');
  }

  if (Array.isArray(schema.oneOf) && schema.oneOf.length > 0) {
    return schema.oneOf.map((item) => wrapUnionMember(schemaToTs(item, indent))).join(' | ');
  }

  if (Array.isArray(schema.anyOf) && schema.anyOf.length > 0) {
    return schema.anyOf.map((item) => wrapUnionMember(schemaToTs(item, indent))).join(' | ');
  }

  if (Array.isArray(schema.allOf) && schema.allOf.length > 0) {
    return schema.allOf.map((item) => wrapUnionMember(schemaToTs(item, indent))).join(' & ');
  }

  if (Array.isArray(schema.type)) {
    const types = schema.type.map((t) => schemaToTs({ ...schema, type: t }, indent));
    return [...new Set(types)].join(' | ');
  }

  switch (schema.type) {
    case 'string':
      return schema.format === 'binary' ? 'string | Blob' : 'string';
    case 'integer':
    case 'number':
      return 'number';
    case 'boolean':
      return 'boolean';
    case 'null':
      return 'null';
    case 'array': {
      const itemType = schemaToTs(schema.items, indent);
      return `${wrapUnionMember(itemType)}[]`;
    }
    case 'object':
    default: {
      const props = schema.properties;
      if (props && typeof props === 'object' && Object.keys(props).length > 0) {
        const required = new Set(Array.isArray(schema.required) ? schema.required : []);
        const pad = ' '.repeat(indent + 2);
        const closePad = ' '.repeat(indent);
        const lines = Object.entries(props).map(([propName, propSchema]) => {
          const opt = required.has(propName) ? '' : '?';
          return `${pad}${escapePropKey(propName)}${opt}: ${schemaToTs(propSchema, indent + 2)};`;
        });
        return `{\n${lines.join('\n')}\n${closePad}}`;
      }
      if (schema.additionalProperties && typeof schema.additionalProperties === 'object') {
        return `Record<string, ${schemaToTs(schema.additionalProperties, indent)}>`;
      }
      if (schema.type === 'object') {
        return 'Record<string, unknown>';
      }
      return 'unknown';
    }
  }
}

function wrapUnionMember(tsType) {
  return tsType.includes('|') || tsType.includes('&') ? `(${tsType})` : tsType;
}

function renderOperation(op, indent) {
  const pad1 = ' '.repeat(indent + 2);
  const pad2 = ' '.repeat(indent + 4);
  const pad3 = ' '.repeat(indent + 6);
  const closePad = ' '.repeat(indent);

  const paramsByLocation = {
    query: [],
    header: [],
    path: [],
    cookie: [],
  };

  for (const param of op.parameters ?? []) {
    if (param && param.in && paramsByLocation[param.in]) {
      paramsByLocation[param.in].push(param);
    }
  }

  const paramLines = [];
  for (const loc of ['query', 'header', 'path', 'cookie']) {
    const list = paramsByLocation[loc];
    if (list.length === 0) {
      paramLines.push(`${pad2}${loc}?: never;`);
    } else {
      const hasRequired = list.some((p) => p.required === true);
      const fields = list
        .map((p) => `${pad3}${escapePropKey(p.name)}${p.required ? '' : '?'}: ${schemaToTs(p.schema, indent + 6)};`)
        .join('\n');
      paramLines.push(`${pad2}${loc}${hasRequired ? '' : '?'}: {\n${fields}\n${pad2}};`);
    }
  }

  let requestBodyLine;
  if (op.requestBody && op.requestBody.content && Object.keys(op.requestBody.content).length > 0) {
    const required = op.requestBody.required === true;
    const contentLines = Object.entries(op.requestBody.content).map(
      ([mediaType, media]) => `${pad3}${JSON.stringify(mediaType)}: ${schemaToTs(media?.schema, indent + 6)};`,
    );
    requestBodyLine = `${pad1}requestBody${required ? '' : '?'}: {\n${pad2}content: {\n${contentLines.join('\n')}\n${pad2}};\n${pad1}};`;
  } else {
    requestBodyLine = `${pad1}requestBody?: never;`;
  }

  const responseLines = [];
  for (const [statusCode, response] of Object.entries(op.responses ?? {})) {
    const statusKey = /^\d+$/.test(statusCode) ? statusCode : JSON.stringify(statusCode);
    const contentEntries = Object.entries(response?.content ?? {});
    if (contentEntries.length > 0) {
      const mediaLines = contentEntries.map(
        ([mediaType, media]) => `${' '.repeat(indent + 8)}${JSON.stringify(mediaType)}: ${schemaToTs(media?.schema, indent + 8)};`,
      );
      responseLines.push(
        `${pad2}${statusKey}: {\n${pad3}headers: {\n${' '.repeat(indent + 8)}[name: string]: unknown;\n${pad3}};\n${pad3}content: {\n${mediaLines.join('\n')}\n${pad3}};\n${pad2}};`,
      );
    } else {
      responseLines.push(
        `${pad2}${statusKey}: {\n${pad3}headers: {\n${' '.repeat(indent + 8)}[name: string]: unknown;\n${pad3}};\n${pad3}content?: never;\n${pad2}};`,
      );
    }
  }

  return [
    '{',
    `${pad1}parameters: {\n${paramLines.join('\n')}\n${pad1}};`,
    requestBodyLine,
    `${pad1}responses: {\n${responseLines.join('\n')}\n${pad1}};`,
    `${closePad}}`,
  ].join('\n');
}

function generate(spec) {
  const operationsMap = new Map();
  const pathEntries = [];
  const httpMethods = ['get', 'put', 'post', 'delete', 'options', 'head', 'patch', 'trace'];

  for (const [pathKey, pathItem] of Object.entries(spec.paths ?? {})) {
    if (!pathItem || typeof pathItem !== 'object') continue;
    const methodLines = [];
    for (const method of httpMethods) {
      const op = pathItem[method];
      if (!op) continue;
      if (op.operationId) {
        operationsMap.set(op.operationId, op);
        methodLines.push(`    ${method}: operations[${JSON.stringify(op.operationId)}];`);
      } else {
        methodLines.push(`    ${method}: ${renderOperation(op, 4)};`);
      }
    }
    for (const method of httpMethods) {
      if (!pathItem[method]) {
        methodLines.push(`    ${method}?: never;`);
      }
    }
    pathEntries.push(`  ${JSON.stringify(pathKey)}: {\n${methodLines.join('\n')}\n  };`);
  }

  const schemaEntries = Object.entries(spec.components?.schemas ?? {}).map(
    ([name, schema]) => `    ${escapePropKey(name)}: ${schemaToTs(schema, 4)};`,
  );

  const operationEntries = [...operationsMap.entries()].map(
    ([opId, op]) => `  ${escapePropKey(opId)}: ${renderOperation(op, 2)};`,
  );

  return [
    '/* eslint-disable */',
    '// Auto-generated from contracts/openapi.json by scripts/generate-openapi-types.mjs.',
    '// Do not edit manually.',
    '',
    'export interface paths {',
    ...pathEntries,
    '}',
    '',
    'export interface components {',
    '  schemas: {',
    ...schemaEntries,
    '  };',
    '}',
    '',
    'export interface operations {',
    ...operationEntries,
    '}',
    '',
  ].join('\n');
}

const spec = JSON.parse(readFileSync(inputPath, 'utf8'));
const generated = generate(spec);

if (checkOnly) {
  if (!existsSync(outputPath)) {
    console.error(`Missing generated OpenAPI types at ${outputPath}. Run "pnpm api:generate".`);
    process.exit(1);
  }
  const existing = readFileSync(outputPath, 'utf8').replace(/\r\n/g, '\n');
  if (existing !== generated) {
    console.error(`Generated OpenAPI types at ${outputPath} are out of date. Run "pnpm api:generate".`);
    process.exit(1);
  }
  console.log('OpenAPI TypeScript definitions are up to date.');
} else {
  mkdirSync(dirname(outputPath), { recursive: true });
  writeFileSync(outputPath, generated, 'utf8');
  console.log(`Generated OpenAPI TypeScript definitions at ${outputPath}.`);
}
