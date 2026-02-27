const API_URL = '/api/nbp';

let requestId = 0;

function nextId() {
  return String(++requestId);
}

export async function nbpRequest(method: string, params?: Record<string, unknown>) {
  const body = {
    jsonrpc: '2.0',
    id: nextId(),
    method,
    ...(params ? { params } : {}),
  };

  const res = await fetch(API_URL, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });

  const data = await res.json();

  if (data.error) {
    throw new Error(data.error.message);
  }

  return data.result;
}

export async function healthCheck() {
  const res = await fetch('/api/nbp/health');
  return res.json();
}

export async function initialize() {
  return nbpRequest('initialize');
}

export async function listTools() {
  return nbpRequest('tools/list');
}

export async function callTool(name: string, args: Record<string, string>) {
  return nbpRequest('tools/call', { name, arguments: args });
}
