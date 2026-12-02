# GuardrailsDemo (.NET 10)

Proyecto de prueba: capa de guardrails para un SaaS de audio personalizado con IA.
El LLM y el TTS están **simulados** por defecto: corre sin API keys ni costos.
Modos reales opcionales y locales: Ollama (LLM) y Piper (TTS).

## Flujo

```
Usuario ─► [1] Cuenta: existe, edad verificada, no suspendida
        ─► [2] Guardrails de ENTRADA (pedido del usuario)
        ─► LLM genera guion            (SimulatedScriptGenerator)
        ─► [3] Guardrails de SALIDA (guion generado)
        ─► TTS genera audio            (SimulatedTtsEngine o PiperTtsEngine)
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

**Resultados posibles:** `Success`, `BlockedAtInput`, `BlockedAtOutput`, `PendingReview`, `UserNotAllowed`, `RejectedInReview`.

## Revisión humana

`PendingReview` **no genera audio**: el pedido queda en una cola hasta que un revisor decide.

| Se detuvo en | Qué se guarda | Al aprobar |
|---|---|---|
| Entrada | Solo el pedido | Se genera el guion y **vuelve a pasar los guardrails de salida** (puede bloquearse o pedir otra revisión) |
| Salida | Pedido + guion | Se usa **exactamente el guion revisado** (no se regenera) y va a TTS |

- Rechazar en la entrada suma strike; en la salida no (fue culpa del modelo).
- Al decidir, el texto del pedido y del guion se borra de la cola; queda solo el resultado.
- Dos revisores no pueden decidir el mismo pedido (el segundo recibe `409`).

```bash
curl localhost:5099/admin/reviews                                    # cola pendiente (con texto)
curl -X POST "localhost:5099/admin/reviews/{referenceId}/approve?reviewer=ana"
curl -X POST "localhost:5099/admin/reviews/{referenceId}/reject?reviewer=ana"
curl "localhost:5099/api/audios/{referenceId}?userId=u-verificado"    # el usuario consulta su pedido
```

**Buenas prácticas incluidas:**
- Mensaje genérico al usuario (no revela qué regla se activó) + `referenceId` para soporte.
- Auditoría guarda el **SHA-256** del prompt, nunca el texto íntimo.
- Strikes: 3 bloqueos en 24 h → cuenta suspendida.
- Un bloqueo en la salida no suma strike (fue culpa del modelo, no del usuario).

## Ejecutar

```bash
dotnet build
dotnet test                                         # pruebas xUnit (las de Ollama/Piper se omiten)
dotnet run --project src/Guardrails.Api --urls http://localhost:5099
```

```bash
curl -X POST localhost:5099/api/audios -H "content-type: application/json" \
  -d '{"userId":"u-verificado","prompt":"Una historia romántica en una cabaña junto al mar"}'

curl localhost:5099/admin/audit     # detalle interno de reglas
```

Usuarios de prueba: `u-verificado`, `u-sin-verificar`.

## TTS real con Piper

[Piper](https://github.com/rhasspy/piper) genera voz en CPU, sin GPU. En una CPU de 4.ª generación,
un guion de ~18 s de audio tarda ~4 s.

**1. Descargar** (la carpeta `tools/piper/` está en `.gitignore`):

```powershell
# Binario de Windows -> crea tools/piper/piper.exe, espeak-ng-data y las DLL
Invoke-WebRequest https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip -OutFile piper.zip
Expand-Archive piper.zip -DestinationPath tools; Remove-Item piper.zip

# Voz (hacen falta los dos archivos: .onnx y .onnx.json)
New-Item -ItemType Directory -Force tools/piper/voices
$base = "https://huggingface.co/rhasspy/piper-voices/resolve/main/es/es_MX/claude/high"
Invoke-WebRequest "$base/es_MX-claude-high.onnx" -OutFile tools/piper/voices/es_MX-claude-high.onnx
Invoke-WebRequest "$base/es_MX-claude-high.onnx.json" -OutFile tools/piper/voices/es_MX-claude-high.onnx.json
```

**2. Activar:** perfil `http-piper` (o `http-ollama-piper`) en Visual Studio, o `Tts:Mode=Piper` en `appsettings.json`.
La respuesta trae `audioUrl` (`/audios/{id}.wav`, servido por la propia API) y la duración real del WAV.

**Voces:** el cliente manda `voiceId`; en `Tts:Piper:Voices` se mapea a un modelo. Un id desconocido usa la voz por
defecto (el cliente nunca elige archivos). Para agregar una voz, descarga sus dos archivos y añade la entrada.

> ⚠️ El binario de Windows (2023) **no funciona** con voces regeneradas para Piper 1.5 (`es_MX-ald-medium`,
> `es_ES-davefx-medium`, `es_ES-sharvard-medium`): fallan con *"aɪ" is not a single codepoint*.
> Compatibles: `es_MX-claude-high`, `es_AR-daniela-high`, `es_MX-ald-x_low`, `es_ES-carlfm-x_low`.

**Licencias:** el repo original de Piper (MIT) está archivado; la continuación (`OHF-Voice/piper1-gpl`) es GPL.
Aquí se usa como proceso aparte. Revisa la licencia de cada voz (su `MODEL_CARD`) antes de uso comercial.

Prueba de integración: `GUARDRAILS_PIPER=1 dotnet test`.

## Pasar a producción

1. **Clasificador real:** implementa `IModerationClassifier` con Llama Guard self-hosted
   (u otro). Las regex son la primera red; el clasificador atrapa paráfrasis.
2. **LLM y TTS reales:** ya hay Ollama y Piper para local; en producción, guardar los audios en blob storage
   (S3 / Azure Blob con URL firmada) en vez de `wwwroot`, y generar el audio en una cola si los guiones son largos.
3. **Persistencia:** `IAuditLog`, `IUserRepository` y `StrikeTracker` → SQL Server / Redis.
4. **Listas fuera del código:** términos y nombres protegidos en DB/config con versionado.
5. **Cola de revisión:** `IReviewQueue` → SQL con el texto cifrado; revisor y `userId` desde el token, no desde la URL; notificar al usuario al decidir.
6. **Proteger `/admin/*`** con autenticación y roles (revisor / auditor).
7. Ampliar los casos de prueba con cada evasión real que veas en logs.
