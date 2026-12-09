#!/usr/bin/env node
import http from 'node:http';
import crypto from 'node:crypto';

const port = Number(process.env.DEV_IDP_PORT ?? 5099);
const audience = process.env.DEV_IDP_AUDIENCE ?? 'dev-web-client';
const issuer = 'https://accounts.google.com';
const hostedDomain = process.env.DEV_IDP_HOSTED_DOMAIN ?? 'chitkara.edu.in';
const kid = 'dev-idp-key-1';

// Generate an ephemeral RSA keypair in memory at startup; never write keys to disk.
const { publicKey, privateKey } = crypto.generateKeyPairSync('rsa', {
  modulusLength: 2048,
});
const publicJwk = publicKey.export({ format: 'jwk' });

function base64Url(input) {
  return Buffer.from(input)
    .toString('base64')
    .replace(/=/g, '')
    .replace(/\+/g, '-')
    .replace(/\//g, '_');
}

function signIdToken({ email, sub, hd = hostedDomain, emailVerified = true, aud = audience }) {
  const now = Math.floor(Date.now() / 1000);
  const header = { alg: 'RS256', typ: 'JWT', kid };
  const payload = {
    iss: issuer,
    aud,
    sub: sub ?? `dev-sub-${email}`,
    email,
    email_verified: emailVerified,
    hd,
    iat: now,
    nbf: now - 30,
    exp: now + 600,
  };
  const encodedHeader = base64Url(JSON.stringify(header));
  const encodedPayload = base64Url(JSON.stringify(payload));
  const signingInput = `${encodedHeader}.${encodedPayload}`;
  const signature = crypto.sign('RSA-SHA256', Buffer.from(signingInput), privateKey);
  return `${signingInput}.${base64Url(signature)}`;
}

function setCors(res) {
  res.setHeader('Access-Control-Allow-Origin', '*');
  res.setHeader('Access-Control-Allow-Methods', 'GET, POST, OPTIONS');
  res.setHeader('Access-Control-Allow-Headers', 'Content-Type');
}

const server = http.createServer((req, res) => {
  setCors(res);
  if (req.method === 'OPTIONS') {
    res.writeHead(204);
    res.end();
    return;
  }

  const baseUrl = `http://127.0.0.1:${port}`;
  if (req.method === 'GET' && req.url === '/.well-known/openid-configuration') {
    res.writeHead(200, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({
      issuer,
      jwks_uri: `${baseUrl}/jwks`,
      id_token_signing_alg_values_supported: ['RS256'],
    }));
    return;
  }

  if (req.method === 'GET' && req.url === '/jwks') {
    res.writeHead(200, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({
      keys: [{ ...publicJwk, kid, use: 'sig', alg: 'RS256' }],
    }));
    return;
  }

  if (req.method === 'POST' && req.url === '/token') {
    let body = '';
    req.on('data', chunk => { body += chunk; });
    req.on('end', () => {
      try {
        const parsed = body ? JSON.parse(body) : {};
        const email = typeof parsed.email === 'string' ? parsed.email.trim() : '';
        if (!email) {
          res.writeHead(400, { 'Content-Type': 'application/json' });
          res.end(JSON.stringify({ error: 'email is required' }));
          return;
        }
        const idToken = signIdToken({
          email,
          sub: typeof parsed.sub === 'string' && parsed.sub ? parsed.sub : undefined,
          hd: typeof parsed.hd === 'string' ? parsed.hd : hostedDomain,
          emailVerified: typeof parsed.emailVerified === 'boolean' ? parsed.emailVerified : true,
          aud: typeof parsed.aud === 'string' ? parsed.aud : audience,
        });
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ idToken }));
      } catch {
        res.writeHead(400, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ error: 'invalid JSON' }));
      }
    });
    return;
  }

  res.writeHead(404, { 'Content-Type': 'application/json' });
  res.end(JSON.stringify({ error: 'not found' }));
});

server.listen(port, '127.0.0.1', () => {
  console.log(`LabSoft dev OIDC IdP stub listening on http://127.0.0.1:${port} (aud=${audience})`);
});
