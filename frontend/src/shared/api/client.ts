// The one place the frontend talks to the backend.
// Every call goes through request(), which adds the login token and turns error replies
// into a normal JavaScript Error with a friendly message.

const TOKEN_KEY = 'stock_playground_token'
const USER_KEY = 'stock_playground_user'

export function getToken(): string | null {
  return localStorage.getItem(TOKEN_KEY)
}

export function saveLogin(token: string, user: unknown) {
  localStorage.setItem(TOKEN_KEY, token)
  localStorage.setItem(USER_KEY, JSON.stringify(user))
}

export function clearLogin() {
  localStorage.removeItem(TOKEN_KEY)
  localStorage.removeItem(USER_KEY)
}

export class ApiError extends Error {
  status: number
  constructor(status: number, message: string) { super(message); this.status = status }
}

export async function request<T>(path: string, options: { method?: string; body?: unknown; signal?: AbortSignal } = {}): Promise<T> {
  const token = getToken()
  const response = await fetch(`/api${path}`, {
    signal: options.signal,
    method: options.method ?? 'GET',
    headers: {
      'Content-Type': 'application/json',
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
    },
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
  })

  if (response.status === 204) return undefined as T

  if (!response.ok) {
    // Proxies can return plain text or HTML instead of the API's JSON message.
    const problem = await response.json().catch(() => null)
    throw new ApiError(response.status, problem?.message ?? 'Something went wrong. Please try again.')
  }
  const text = await response.text()
  return (text ? JSON.parse(text) : null) as T
}

export const api = {
  get: <T>(path: string) => request<T>(path),
  post: <T>(path: string, body?: unknown) => request<T>(path, { method: 'POST', body }),
  put: <T>(path: string, body?: unknown) => request<T>(path, { method: 'PUT', body }),
  delete: <T>(path: string) => request<T>(path, { method: 'DELETE' }),
}
