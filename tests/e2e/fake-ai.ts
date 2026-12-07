// A stand-in for the OpenAI-compatible AI routes (Scaleway in production), for the beta E2E stack only
// (compose.beta.yaml). It answers the three calls the API makes, so the meeting agent and voice control run metered and
// a workspace can use up its AI hours in one step:
//
// - POST /v1/audio/transcriptions: every utterance is heard as "is the coffee ready".
// - POST /v1/chat/completions, by the response schema's name: voice control ("voice") and the meeting agent
//   ("proposals") understand nothing, so nothing changes; tidying ("tidy") returns the text as it came.
//   Usage is 1,000 input tokens, or 1,000,000 when the utterance says "a million tokens". At the stack's rate of
//   €1 per million input tokens that one call spends €1, a whole month of one seat's hours (compose.beta.yaml).
//
// Runs under Bun (`bun fake-ai.ts`), with no dependencies.
const heard = 'is the coffee ready';

type Message = { role: string; content: string };
type Completion = { messages?: Message[]; response_format?: { json_schema?: { name?: string } } };

function answer(schema: string | undefined, said: string): unknown {
  switch (schema) {
    case 'voice':
      return { kind: 'none', actions: [], navigate: { view: 'none', issue: '', project: '', assignee: '', sprint: '' } };
    case 'tidy':
      return { text: said };
    default:
      return { actions: [] };
  }
}

Bun.serve({
  port: Number(process.env.PORT ?? 8080),
  async fetch(request) {
    const { pathname } = new URL(request.url);
    if (request.method === 'GET' && pathname === '/health') return new Response('ok');
    if (request.method !== 'POST') return new Response('Not found', { status: 404 });

    if (pathname.endsWith('/audio/transcriptions')) {
      await request.formData();
      return Response.json({ text: heard });
    }

    if (pathname.endsWith('/chat/completions')) {
      const body = (await request.json()) as Completion;
      const user = body.messages?.find((m) => m.role === 'user')?.content ?? '{}';
      // The meeting agent and voice control send the newest utterance as `utterance`; tidying sends `text`.
      const context = JSON.parse(user) as { utterance?: string; text?: string };
      const said = context.utterance ?? context.text ?? '';
      const schema = body.response_format?.json_schema?.name;
      const prompt = /a million tokens/i.test(said) ? 1_000_000 : 1_000;
      console.log(`${schema ?? 'chat'}: "${said}" (${prompt} input tokens)`);
      return Response.json({
        choices: [{ index: 0, finish_reason: 'stop', message: { role: 'assistant', content: JSON.stringify(answer(schema, said)) } }],
        usage: { prompt_tokens: prompt, completion_tokens: 10, total_tokens: prompt + 10 },
      });
    }

    return new Response('Not found', { status: 404 });
  },
});
console.log('fake AI listening');
