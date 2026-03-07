# Diana v1.5 — Context Layers + Prompt Caching

## Problema
El plan y el progreso se pierden cuando la historia se comprime.
El LLM olvida qué estaba haciendo y empieza a improvisar → loops, costo extra.

## Solución: Context Layers

Cada request al LLM se construye con 4 capas:

```
┌─────────────────────────────────────┐
│ CAPA 1: System Prompt (permanente)  │  Quién eres, reglas
├─────────────────────────────────────┤
│ CAPA 2: Plan (permanente)           │  Qué vas a hacer (roadmap)
├─────────────────────────────────────┤
│ CAPA 3: Progress (permanente)       │  Qué ya hiciste (archivos explorados/escritos)
├─────────────────────────────────────┤
│ CAPA 4: Historial (se comprime)     │  Tool calls, resultados, comentarios del LLM
└─────────────────────────────────────┘
```

- Capas 1-3: se envían **siempre** en cada request. Nunca se comprimen.
- Capa 4: sliding window, se comprime cuando crece.

## Solución: Prompt Caching (Claude API)

Claude cachea el prefijo del prompt. Si mandamos siempre en el mismo orden:
- System prompt → CACHED (90% descuento en input tokens)
- Plan → CACHED (no cambia durante la sesión)
- Progress → crece poco a poco
- Historia → cambia cada turno (sin cache)

### Implementación
- Agregar header `anthropic-beta: prompt-caching-2024-07-31` al request
- Marcar system prompt con `cache_control: { type: "ephemeral" }`
- El plan va como segundo mensaje (user) con cache_control

## Archivos a modificar

1. **AgentLoop.cs** — Inyectar plan como contexto pinneado (no solo progress)
2. **PlanningAgentLoop.cs** — Igual, pinnear plan en cada request
3. **ClaudeClient.cs** — Agregar soporte para prompt caching headers
4. **LLMConfig.cs** / config.json — Flag para habilitar caching

## Estimación de impacto

| Concepto | Antes | Después |
|---|---|---|
| Plan perdido en turn 5+ | Sí | No (pinneado) |
| System prompt re-procesado | 100% cada turno | ~10% (cached) |
| Costo calculadora | $1.06 | ~$0.70-0.80 |

## Estado

- [x] Branch creada: `feature/caching-and-layers`
- [ ] Plan pinneado en AgentLoop
- [ ] Plan pinneado en PlanningAgentLoop
- [ ] Prompt caching en ClaudeClient
- [ ] Test con calculadora
