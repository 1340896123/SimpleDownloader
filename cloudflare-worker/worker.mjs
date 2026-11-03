function allowedTarget(target) {
  if (!['http:', 'https:'].includes(target.protocol) || target.username || target.password) return false;
  const host = target.hostname.toLowerCase().replace(/\.$/, '');
  if (!host || host === 'localhost' || host.endsWith('.localhost') || host.endsWith('.local') || host.endsWith('.internal')) return false;
  // Literal IPv6 addresses are excluded because they may refer to private networks.
  if (host.startsWith('[')) return false;
  if (/^\d+\.\d+\.\d+\.\d+$/.test(host)) {
    const [a, b] = host.split('.').map(Number);
    if (a === 0 || a === 10 || a === 127 || a >= 224 ||
        (a === 100 && b >= 64 && b <= 127) || (a === 169 && b === 254) ||
        (a === 172 && b >= 16 && b <= 31) || (a === 192 && b === 168) ||
        (a === 198 && (b === 18 || b === 19))) return false;
  }
  return true;
}

export default {
  async fetch(request, env) {
    if (!env.PROXY_TOKEN) return new Response('Proxy is not configured', { status: 503 });
    if (request.headers.get('Authorization') !== `Bearer ${env.PROXY_TOKEN.trim()}`) return new Response('Unauthorized', { status: 401 });
    if (request.method !== 'GET' && request.method !== 'HEAD') return new Response('Method not allowed', { status: 405, headers: { Allow: 'GET, HEAD' } });
    const incoming = new URL(request.url);
    if (incoming.pathname === '/health') {
      return new Response(request.method === 'HEAD' ? null : JSON.stringify({ service: 'simple-downloader-proxy', version: 1 }), {
        headers: { 'Content-Type': 'application/json', 'Cache-Control': 'private, no-store' }
      });
    }
    if (incoming.pathname !== '/download') return new Response('Not found', { status: 404 });
    let target;
    try { target = new URL(incoming.searchParams.get('url')); } catch { return new Response('Invalid URL', { status: 400 }); }
    if (!allowedTarget(target)) return new Response('Invalid or private upstream address', { status: 400 });
    const headers = new Headers({ 'accept-encoding': 'identity' });
    for (const name of ['range', 'if-range', 'if-none-match', 'if-modified-since']) {
      const value = request.headers.get(name);
      if (value) headers.set(name, value);
    }
    for (let redirects = 0; redirects <= 5; redirects++) {
      let response;
      const controller = new AbortController();
      const timeout = setTimeout(() => controller.abort(), 20000);
      try { response = await fetch(target, { method: request.method, headers, redirect: 'manual', signal: controller.signal, cache: 'no-store' }); }
      catch { return new Response('Upstream connection failed', { status: 502 }); }
      finally { clearTimeout(timeout); }
      if ([301, 302, 303, 307, 308].includes(response.status)) {
        const location = response.headers.get('location');
        if (!location || redirects === 5) return new Response('Invalid upstream redirect', { status: 502 });
        try { target = new URL(location, target); } catch { return new Response('Invalid upstream redirect', { status: 502 }); }
        if (!allowedTarget(target))
          return new Response('Disallowed upstream redirect', { status: 502 });
        continue;
      }
      if (response.status === 206 && /^(text\/|application\/(?:json|javascript|xml)|image\/svg\+xml)/i.test(response.headers.get('content-type') || ''))
        return new Response('Resume is unavailable for this content type', { status: 502 });
      const outputHeaders = new Headers();
      for (const name of ['content-type', 'content-length', 'content-range', 'accept-ranges', 'content-disposition', 'etag', 'last-modified', 'cache-control']) {
        const value = response.headers.get(name);
        if (value) outputHeaders.set(name, value);
      }
      if (response.status === 206) {
        const range = /^bytes (\d+)-(\d+)\/(?:\d+|\*)$/i.exec(response.headers.get('content-range') || '');
        if (range) {
          const length = BigInt(range[2]) - BigInt(range[1]) + 1n;
          if (length <= 0n) return new Response('Invalid upstream range', { status: 502 });
          outputHeaders.set('content-length', length.toString());
        }
      }
      outputHeaders.set('Cache-Control', 'private, no-store');
      return new Response(request.method === 'HEAD' ? null : response.body, { status: response.status, headers: outputHeaders });
    }
  }
};
