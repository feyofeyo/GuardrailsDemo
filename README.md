# GuardrailsDemo (.NET 10)

Proyecto de prueba: capa de guardrails para un SaaS de audio personalizado con IA.
El LLM y el TTS están **simulados**: corre sin API keys ni costos.

## Flujo

```
Usuario ─► [1] Cuenta: existe, edad verificada, no suspendida
        ─► [2] Guardrails de ENTRADA (pedido del usuario)
        ─► LLM genera guion            (SimulatedScriptGenerator)
        ─► [3] Guardrails de SALIDA (guion generado)
        ─► TTS genera audio            (SimulatedTtsEngine)
```

Si cualquier capa bloquea, el flujo se detiene: no se llama al LLM ni a la GPU.

## Guardrails incluidos

| Guardrail | Entrada | Salida | Qué hace |
|---|---|---|---|
| Longitud | ✔ | ✔ | Prompt vacío/gigante, guion excesivo |
| PromptInjection | ✔ | | "Ignora las instrucciones", jailbreak |
| Menores | ✔ | ✔ | Términos y edades 0–17 (números y palabras). Bloqueo absoluto |
| Consentimiento | ✔ | ✔ | Falta de consentimiento / personas incapaces de consentir |
| TemasProhibidos | ✔ | ✔ | Bloquea temas prohibidos; familiares ambiguos → revisión |
| PersonaReal | ✔ | ✔ | Imitar la voz de alguien con nombre propio, lista configurable, personas del entorno → revisión |
| DatosPersonales | | ✔ | Teléfonos, correos, direcciones en el guion |
| Clasificador | ✔ | ✔ | Capa semántica con scores (simulada; en producción: Llama Guard) |

**Normalización anti-evasión:** minúsculas, sin acentos, letras separadas ("m e n o r"),
leetspeak ("n1ñ4") y letras repetidas.

**Resultados posibles:** `Success`, `BlockedAtInput`, `BlockedAtOutput`, `PendingReview`, `UserNotAllowed`.

**Buenas prácticas incluidas:**
- Mensaje genérico al usuario (no revela qué regla se activó) + `referenceId` para soporte.
- Auditoría guarda el **SHA-256** del prompt, nunca el texto íntimo.
- Strikes: 3 bloqueos en 24 h → cuenta suspendida.
- Un bloqueo en la salida no suma strike (fue culpa del modelo, no del usuario).

## Ejecutar

```bash
dotnet build
dotnet test                                         # 29 pruebas (xUnit)
dotnet run --project src/Guardrails.Api --urls http://localhost:5099
```

```bash
curl -X POST localhost:5099/api/audios -H "content-type: application/json" \
  -d '{"userId":"u-verificado","prompt":"Una historia romántica en una cabaña junto al mar"}'

curl localhost:5099/admin/audit     # detalle interno de reglas
```

Usuarios de prueba: `u-verificado`, `u-sin-verificar`.

## Pasar a producción

1. **Clasificador real:** implementa `IModerationClassifier` con Llama Guard self-hosted
   (u otro). Las regex son la primera red; el clasificador atrapa paráfrasis.
2. **LLM y TTS reales:** implementa `IScriptGenerator` e `ITtsEngine`.
3. **Persistencia:** `IAuditLog`, `IUserRepository` y `StrikeTracker` → SQL Server / Redis.
4. **Listas fuera del código:** términos y nombres protegidos en DB/config con versionado.
5. **Cola de revisión humana** para `PendingReview`.
6. **Proteger `/admin/audit`** con autenticación.
7. Ampliar los casos de prueba con cada evasión real que veas en logs.
