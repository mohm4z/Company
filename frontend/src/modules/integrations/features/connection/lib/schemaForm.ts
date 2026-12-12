/**
 * The subset of JSON Schema (draft 2020-12, as Integration exports a connector's settings type) the settings form
 * renders: an object of string / integer / number / boolean properties, with `enum`, `format: uri`, min/max length and
 * value, `pattern`, `description` and `required`. A property of another shape is edited as JSON text.
 */
export type FieldKind = 'string' | 'url' | 'integer' | 'number' | 'boolean' | 'enum' | 'json';

export interface SchemaField {
  name: string;
  kind: FieldKind;
  required: boolean;
  nullable: boolean;
  description?: string;
  options?: string[];
  minLength?: number;
  maxLength?: number;
  minimum?: number;
  maximum?: number;
  pattern?: string;
}

type Json = Record<string, unknown>;

const typesOf = (schema: Json): string[] => {
  const type = schema.type;
  if (Array.isArray(type)) return type.filter((t): t is string => typeof t === 'string');
  return typeof type === 'string' ? [type] : [];
};

const num = (value: unknown) => (typeof value === 'number' ? value : undefined);

export function fieldsOf(schema: unknown): SchemaField[] {
  if (!schema || typeof schema !== 'object') return [];
  const root = schema as Json;
  const properties = (root.properties ?? {}) as Record<string, Json>;
  const required = new Set(Array.isArray(root.required) ? (root.required as string[]) : []);
  return Object.entries(properties).map(([name, property]) => {
    const types = typesOf(property);
    const nullable = types.includes('null');
    const main = types.find((t) => t !== 'null');
    const options = Array.isArray(property.enum) ? (property.enum as unknown[]).filter((v): v is string => typeof v === 'string') : undefined;
    const kind: FieldKind = options?.length
      ? 'enum'
      : main === 'string'
        ? property.format === 'uri'
          ? 'url'
          : 'string'
        : main === 'integer' || main === 'number' || main === 'boolean'
          ? main
          : 'json';
    return {
      name,
      kind,
      required: required.has(name),
      nullable,
      description: typeof property.description === 'string' ? property.description : undefined,
      options,
      minLength: num(property.minLength),
      maxLength: num(property.maxLength),
      minimum: num(property.minimum),
      maximum: num(property.maximum),
      pattern: typeof property.pattern === 'string' ? property.pattern : undefined,
    };
  });
}

/** Form text of a settings value. */
export function toText(field: SchemaField, value: unknown): string {
  if (value === undefined || value === null) return '';
  if (field.kind === 'json') return JSON.stringify(value, null, 2);
  return String(value);
}

export type FieldError = 'required' | 'tooShort' | 'tooLong' | 'notNumber' | 'tooSmall' | 'tooLarge' | 'pattern' | 'notJson' | 'notUrl';

/** Turns the form's text back into a settings value; an error key instead when it is not valid. */
export function fromText(field: SchemaField, text: string): { value: unknown } | { error: FieldError } {
  const trimmed = field.kind === 'json' ? text.trim() : text;
  if (trimmed === '' && field.kind !== 'boolean') {
    if (field.required) return { error: 'required' };
    return { value: field.nullable ? null : undefined };
  }
  switch (field.kind) {
    case 'boolean':
      return { value: text === 'true' };
    case 'integer':
    case 'number': {
      const n = Number(trimmed);
      if (!Number.isFinite(n) || (field.kind === 'integer' && !Number.isInteger(n))) return { error: 'notNumber' };
      if (field.minimum !== undefined && n < field.minimum) return { error: 'tooSmall' };
      if (field.maximum !== undefined && n > field.maximum) return { error: 'tooLarge' };
      return { value: n };
    }
    case 'json':
      try {
        return { value: JSON.parse(trimmed) };
      } catch {
        return { error: 'notJson' };
      }
    default: {
      if (field.minLength !== undefined && trimmed.length < field.minLength) return { error: 'tooShort' };
      if (field.maxLength !== undefined && trimmed.length > field.maxLength) return { error: 'tooLong' };
      if (field.kind === 'url' && !URL.canParse(trimmed)) return { error: 'notUrl' };
      if (field.pattern && !new RegExp(field.pattern, 'u').test(trimmed)) return { error: 'pattern' };
      return { value: trimmed };
    }
  }
}
