import {NextRequest, NextResponse} from 'next/server';
import {isNativeApiRequest} from './lib/native-api-policy';

export function proxy(request: NextRequest) {
  if (isNativeApiRequest(request.method, request.nextUrl.pathname)) return NextResponse.next();
  return NextResponse.json({error:'Route indisponible.'}, {
    status:404, headers:{'Cache-Control':'no-store'},
  });
}
