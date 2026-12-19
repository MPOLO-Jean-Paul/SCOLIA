export const nativeActions = new Set(['login', 'learner-search', 'logout']);

export function isNativeApiRequest(method: string, pathname: string): boolean {
  if (pathname === '/api/health') return method === 'GET' || method === 'HEAD';
  return method === 'POST' && pathname.startsWith('/api/') && nativeActions.has(pathname.slice(5));
}
