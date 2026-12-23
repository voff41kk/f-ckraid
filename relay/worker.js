// Бесплатный WebSocket Relay для F*CK RAID (Cloudflare Workers + Durable Objects)
// Развёртывание за 2 минуты: npx wrangler deploy
// В настройках отряда F*CK RAID укажи: wss://<твой-воркер>.workers.dev/ws?room=XXXX

export class SquadRoom {
  constructor(state) {
    this.state = state;
    this.clients = new Set();
  }

  async fetch(request) {
    const pair = new WebSocketPair();
    const [client, server] = Object.values(pair);
    server.accept();
    this.clients.add(server);

    server.addEventListener('message', (evt) => {
      for (const peer of this.clients) {
        if (peer !== server && peer.readyState === 1) {
          try { peer.send(evt.data); } catch {}
        }
      }
    });

    const cleanup = () => this.clients.delete(server);
    server.addEventListener('close', cleanup);
    server.addEventListener('error', cleanup);

    return new Response(null, { status: 101, webSocket: client });
  }
}

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (request.headers.get('Upgrade') !== 'websocket') {
      return new Response('F*CK RAID Relay OK');
    }
    const room = (url.searchParams.get('room') || 'DEFAULT').toUpperCase().slice(0, 24);
    const id = env.SQUAD_ROOMS.idFromName(room);
    return env.SQUAD_ROOMS.get(id).fetch(request);
  },
};
