import { useEffect, useState, useCallback } from 'react'
import './App.css'
import { healthCheck, initialize, listTools, callTool } from '@/lib/api'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Input } from '@/components/ui/input'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Spinner } from '@/components/ui/spinner'

interface ServerInfo {
  name: string
  version: string
}

interface Tool {
  name: string
  description: string
  inputSchema: {
    properties: Record<string, { type: string; description: string }>
    required: string[]
  }
}

// Fallback schemas for tools that don't declare inputSchema properties
const TOOL_SCHEMAS: Record<string, { properties: Record<string, { type: string; description: string }>; required: string[] }> = {
  analyze_project: {
    properties: { path: { type: 'string', description: 'Path to directory to analyze' } },
    required: ['path'],
  },
  dotnet_build: {
    properties: { path: { type: 'string', description: 'Path to .csproj or .sln' }, configuration: { type: 'string', description: 'Debug or Release' } },
    required: ['path'],
  },
  generate_code: {
    properties: { template: { type: 'string', description: 'class, interface, or controller' }, name: { type: 'string', description: 'Name of the type' }, namespace: { type: 'string', description: 'Namespace (optional)' } },
    required: ['template', 'name'],
  },
  search_code: {
    properties: { query: { type: 'string', description: 'Natural language query (e.g. "authentication logic")' }, topK: { type: 'string', description: 'Number of results (default 5)' } },
    required: ['query'],
  },
}

interface LogEntry {
  id: number
  timestamp: string
  method: string
  status: 'success' | 'error'
  duration: number
  preview: string
}

let logId = 0

function App() {
  const [status, setStatus] = useState<'connecting' | 'online' | 'offline'>('connecting')
  const [serverInfo, setServerInfo] = useState<ServerInfo | null>(null)
  const [tools, setTools] = useState<Tool[]>([])
  const [logs, setLogs] = useState<LogEntry[]>([])

  // Tool call state
  const [selectedTool, setSelectedTool] = useState('')
  const [toolArgs, setToolArgs] = useState<Record<string, string>>({})
  const [toolResult, setToolResult] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)

  // Analyze state
  const [analyzePath, setAnalyzePath] = useState('')
  const [analyzeResult, setAnalyzeResult] = useState<string | null>(null)
  const [analyzing, setAnalyzing] = useState(false)

  // Search state
  const [searchQuery, setSearchQuery] = useState('')
  const [searchResult, setSearchResult] = useState<string | null>(null)
  const [searching, setSearching] = useState(false)
  const [indexed, setIndexed] = useState(false)

  // Generate state
  const [genTemplate, setGenTemplate] = useState('class')
  const [genName, setGenName] = useState('')
  const [genNamespace, setGenNamespace] = useState('')
  const [genResult, setGenResult] = useState<string | null>(null)
  const [generating, setGenerating] = useState(false)

  const addLog = useCallback((method: string, status: 'success' | 'error', duration: number, preview: string) => {
    setLogs(prev => [{
      id: ++logId,
      timestamp: new Date().toLocaleTimeString(),
      method,
      status,
      duration,
      preview: preview.slice(0, 120),
    }, ...prev].slice(0, 50))
  }, [])

  useEffect(() => {
    async function connect() {
      try {
        await healthCheck()
        const initResult = await initialize()
        setServerInfo(initResult.serverInfo)
        const toolsResult = await listTools()
        setTools(toolsResult.tools)
        setStatus('online')
        addLog('initialize + tools/list', 'success', 0, `Connected. ${toolsResult.tools.length} tools available.`)
      } catch {
        setStatus('offline')
      }
    }
    connect()
  }, [addLog])

  const currentToolRaw = tools.find(t => t.name === selectedTool)
  const currentTool = currentToolRaw ? {
    ...currentToolRaw,
    inputSchema: Object.keys(currentToolRaw.inputSchema.properties).length > 0
      ? currentToolRaw.inputSchema
      : (TOOL_SCHEMAS[currentToolRaw.name] ?? currentToolRaw.inputSchema)
  } : undefined

  async function handleCallTool() {
    if (!selectedTool) return
    setLoading(true)
    setToolResult(null)
    const start = performance.now()
    try {
      const result = await callTool(selectedTool, toolArgs)
      const duration = Math.round(performance.now() - start)
      const text = result.content?.[0]?.text ?? JSON.stringify(result)
      setToolResult(text)
      addLog(`tools/call → ${selectedTool}`, 'success', duration, text)
    } catch (e: unknown) {
      const msg = e instanceof Error ? e.message : 'Unknown error'
      setToolResult(`Error: ${msg}`)
      addLog(`tools/call → ${selectedTool}`, 'error', Math.round(performance.now() - start), msg)
    } finally {
      setLoading(false)
    }
  }

  async function handleAnalyze() {
    if (!analyzePath) return
    setAnalyzing(true)
    setAnalyzeResult(null)
    const start = performance.now()
    try {
      const result = await callTool('analyze_project', { path: analyzePath })
      const text = result.content?.[0]?.text ?? JSON.stringify(result)
      const duration = Math.round(performance.now() - start)
      setAnalyzeResult(text)
      addLog('analyze_project', 'success', duration, text)
    } catch (e: unknown) {
      const msg = e instanceof Error ? e.message : 'Unknown error'
      setAnalyzeResult(`Error: ${msg}`)
      addLog('analyze_project', 'error', Math.round(performance.now() - start), msg)
    } finally {
      setAnalyzing(false)
    }
  }

  async function handleIndex() {
    setIndexed(false)
    const start = performance.now()
    try {
      const res = await fetch('/api/nbp/index', { method: 'POST' })
      const data = await res.json()
      const duration = Math.round(performance.now() - start)
      setIndexed(true)
      addLog('index', 'success', duration, JSON.stringify(data))
    } catch (e: unknown) {
      const msg = e instanceof Error ? e.message : 'Unknown error'
      addLog('index', 'error', Math.round(performance.now() - start), msg)
    }
  }

  async function handleSearch() {
    if (!searchQuery) return
    setSearching(true)
    setSearchResult(null)
    const start = performance.now()
    try {
      const result = await callTool('search_code', { query: searchQuery })
      const text = result.content?.[0]?.text ?? JSON.stringify(result)
      const duration = Math.round(performance.now() - start)
      setSearchResult(text)
      addLog('search_code', 'success', duration, text)
    } catch (e: unknown) {
      const msg = e instanceof Error ? e.message : 'Unknown error'
      setSearchResult(`Error: ${msg}`)
      addLog('search_code', 'error', Math.round(performance.now() - start), msg)
    } finally {
      setSearching(false)
    }
  }

  async function handleGenerate() {
    if (!genName) return
    setGenerating(true)
    setGenResult(null)
    const start = performance.now()
    try {
      const args: Record<string, string> = { template: genTemplate, name: genName }
      if (genNamespace) args.namespace = genNamespace
      const result = await callTool('dotnet_code_generate', args)
      const text = result.content?.[0]?.text ?? JSON.stringify(result)
      const parsed = JSON.parse(text)
      const duration = Math.round(performance.now() - start)
      setGenResult(parsed.Code ?? text)
      addLog('dotnet_code_generate', 'success', duration, parsed.Code?.slice(0, 100) ?? text)
    } catch (e: unknown) {
      const msg = e instanceof Error ? e.message : 'Unknown error'
      setGenResult(`Error: ${msg}`)
      addLog('dotnet_code_generate', 'error', Math.round(performance.now() - start), msg)
    } finally {
      setGenerating(false)
    }
  }

  return (
    <div className="min-h-screen bg-background">
      {/* Header */}
      <header className="border-b">
        <div className="max-w-6xl mx-auto px-6 py-4 flex items-center justify-between">
          <div className="flex items-center gap-3">
            <div className="w-8 h-8 bg-primary rounded-lg flex items-center justify-center">
              <span className="text-primary-foreground font-bold text-sm">NB</span>
            </div>
            <div>
              <h1 className="text-lg font-semibold leading-none">NETBrain</h1>
              <p className="text-xs text-muted-foreground mt-0.5">Dashboard</p>
            </div>
          </div>
          <div className="flex items-center gap-3">
            {serverInfo && (
              <span className="text-xs text-muted-foreground">
                v{serverInfo.version}
              </span>
            )}
            <Badge variant={status === 'online' ? 'default' : status === 'connecting' ? 'secondary' : 'destructive'}>
              {status === 'online' && <span className="w-1.5 h-1.5 bg-green-400 rounded-full mr-1" />}
              {status}
            </Badge>
          </div>
        </div>
      </header>

      <main className="max-w-6xl mx-auto px-6 py-6 space-y-6">
        {status === 'offline' ? (
          <Card>
            <CardContent className="py-12 text-center">
              <p className="text-muted-foreground">Cannot connect to NETBrain server at localhost:5000</p>
              <Button className="mt-4" onClick={() => window.location.reload()}>Retry</Button>
            </CardContent>
          </Card>
        ) : status === 'connecting' ? (
          <Card>
            <CardContent className="py-12 flex items-center justify-center gap-2">
              <Spinner />
              <span className="text-muted-foreground">Connecting to NETBrain server...</span>
            </CardContent>
          </Card>
        ) : (
          <>
            {/* Stats */}
            <div className="grid grid-cols-3 gap-4">
              <Card>
                <CardHeader className="pb-2">
                  <CardDescription>Status</CardDescription>
                  <CardTitle className="text-2xl text-green-600">Healthy</CardTitle>
                </CardHeader>
              </Card>
              <Card>
                <CardHeader className="pb-2">
                  <CardDescription>Tools Available</CardDescription>
                  <CardTitle className="text-2xl">{tools.length}</CardTitle>
                </CardHeader>
              </Card>
              <Card>
                <CardHeader className="pb-2">
                  <CardDescription>Requests</CardDescription>
                  <CardTitle className="text-2xl">{logs.length}</CardTitle>
                </CardHeader>
              </Card>
            </div>

            {/* Main Tabs */}
            <Tabs defaultValue="analyze">
              <TabsList>
                <TabsTrigger value="analyze">Analyze</TabsTrigger>
                <TabsTrigger value="search">Search</TabsTrigger>
                <TabsTrigger value="generate">Generate</TabsTrigger>
                <TabsTrigger value="tools">Tools</TabsTrigger>
                <TabsTrigger value="logs">Logs</TabsTrigger>
              </TabsList>

              {/* Analyze Tab */}
              <TabsContent value="analyze">
                <Card>
                  <CardHeader>
                    <CardTitle>Project Analyzer</CardTitle>
                    <CardDescription>Analyze a .NET project or solution structure</CardDescription>
                  </CardHeader>
                  <CardContent className="space-y-4">
                    <div className="flex gap-2">
                      <Input
                        placeholder="Path to .csproj or directory (e.g. C:/Projects/MyApp/MyApp.csproj)"
                        value={analyzePath}
                        onChange={e => setAnalyzePath(e.target.value)}
                        onKeyDown={e => e.key === 'Enter' && handleAnalyze()}
                      />
                      <Button onClick={handleAnalyze} disabled={analyzing || !analyzePath}>
                        {analyzing ? <Spinner className="mr-2" /> : null}
                        Analyze
                      </Button>
                    </div>
                    {analyzeResult && (
                      <pre className="bg-muted rounded-lg p-4 text-sm overflow-auto max-h-96 whitespace-pre-wrap">
                        {tryFormatJson(analyzeResult)}
                      </pre>
                    )}
                  </CardContent>
                </Card>
              </TabsContent>

              {/* Search Tab */}
              <TabsContent value="search">
                <Card>
                  <CardHeader>
                    <CardTitle>Semantic Code Search</CardTitle>
                    <CardDescription>Search your codebase using natural language powered by vector embeddings</CardDescription>
                  </CardHeader>
                  <CardContent className="space-y-4">
                    {!indexed && (
                      <div className="flex items-center gap-3 p-3 rounded-lg border border-dashed">
                        <p className="text-sm text-muted-foreground flex-1">Index your project first to enable semantic search</p>
                        <Button variant="outline" size="sm" onClick={handleIndex}>Index Project</Button>
                      </div>
                    )}
                    {indexed && (
                      <Badge variant="secondary">Project indexed</Badge>
                    )}
                    <div className="flex gap-2">
                      <Input
                        placeholder='Search with natural language (e.g. "where is authentication handled?")'
                        value={searchQuery}
                        onChange={e => setSearchQuery(e.target.value)}
                        onKeyDown={e => e.key === 'Enter' && handleSearch()}
                      />
                      <Button onClick={handleSearch} disabled={searching || !searchQuery}>
                        {searching ? <Spinner className="mr-2" /> : null}
                        Search
                      </Button>
                    </div>
                    {searchResult && (
                      <pre className="bg-muted rounded-lg p-4 text-sm overflow-auto max-h-[500px] whitespace-pre-wrap">
                        {searchResult}
                      </pre>
                    )}
                  </CardContent>
                </Card>
              </TabsContent>

              {/* Generate Tab */}
              <TabsContent value="generate">
                <Card>
                  <CardHeader>
                    <CardTitle>Code Generator</CardTitle>
                    <CardDescription>Generate C# code using Roslyn</CardDescription>
                  </CardHeader>
                  <CardContent className="space-y-4">
                    <div className="grid grid-cols-3 gap-3">
                      <Select value={genTemplate} onValueChange={setGenTemplate}>
                        <SelectTrigger className="w-full">
                          <SelectValue placeholder="Template" />
                        </SelectTrigger>
                        <SelectContent>
                          <SelectItem value="class">Class</SelectItem>
                          <SelectItem value="interface">Interface</SelectItem>
                          <SelectItem value="controller">Controller</SelectItem>
                        </SelectContent>
                      </Select>
                      <Input
                        placeholder="Name (e.g. UserService)"
                        value={genName}
                        onChange={e => setGenName(e.target.value)}
                      />
                      <Input
                        placeholder="Namespace (optional)"
                        value={genNamespace}
                        onChange={e => setGenNamespace(e.target.value)}
                      />
                    </div>
                    <Button onClick={handleGenerate} disabled={generating || !genName}>
                      {generating ? <Spinner className="mr-2" /> : null}
                      Generate Code
                    </Button>
                    {genResult && (
                      <pre className="bg-muted rounded-lg p-4 text-sm overflow-auto max-h-96 whitespace-pre-wrap font-mono">
                        {genResult}
                      </pre>
                    )}
                  </CardContent>
                </Card>
              </TabsContent>

              {/* Tools Tab */}
              <TabsContent value="tools">
                <div className="grid grid-cols-2 gap-4">
                  {/* Tool List */}
                  <Card>
                    <CardHeader>
                      <CardTitle>Available Tools</CardTitle>
                      <CardDescription>Select a tool to call it directly via NBP</CardDescription>
                    </CardHeader>
                    <CardContent className="space-y-2">
                      {tools.map(tool => (
                        <button
                          key={tool.name}
                          onClick={() => { setSelectedTool(tool.name); setToolArgs({}); setToolResult(null) }}
                          className={`w-full text-left p-3 rounded-lg border transition-colors ${
                            selectedTool === tool.name ? 'border-primary bg-primary/5' : 'hover:bg-muted'
                          }`}
                        >
                          <div className="font-mono text-sm font-medium">{tool.name}</div>
                          <div className="text-xs text-muted-foreground mt-1">{tool.description}</div>
                        </button>
                      ))}
                    </CardContent>
                  </Card>

                  {/* Tool Call */}
                  <Card>
                    <CardHeader>
                      <CardTitle>{currentTool ? currentTool.name : 'Select a tool'}</CardTitle>
                      <CardDescription>
                        {currentTool ? currentTool.description : 'Pick a tool from the left to configure and execute it'}
                      </CardDescription>
                    </CardHeader>
                    <CardContent className="space-y-3">
                      {currentTool && (
                        <>
                          {Object.entries(currentTool.inputSchema.properties).map(([key, prop]) => (
                            <div key={key}>
                              <label className="text-sm font-medium flex items-center gap-2">
                                {key}
                                {currentTool.inputSchema.required.includes(key) && (
                                  <Badge variant="outline" className="text-[10px]">required</Badge>
                                )}
                              </label>
                              <Input
                                className="mt-1"
                                placeholder={prop.description || key}
                                value={toolArgs[key] ?? ''}
                                onChange={e => setToolArgs(prev => ({ ...prev, [key]: e.target.value }))}
                              />
                            </div>
                          ))}
                          <Button onClick={handleCallTool} disabled={loading} className="w-full">
                            {loading ? <Spinner className="mr-2" /> : null}
                            Execute
                          </Button>
                        </>
                      )}
                      {toolResult && (
                        <pre className="bg-muted rounded-lg p-4 text-xs overflow-auto max-h-80 whitespace-pre-wrap">
                          {tryFormatJson(toolResult)}
                        </pre>
                      )}
                    </CardContent>
                  </Card>
                </div>
              </TabsContent>

              {/* Logs Tab */}
              <TabsContent value="logs">
                <Card>
                  <CardHeader>
                    <CardTitle>Request Log</CardTitle>
                    <CardDescription>Recent NBP protocol calls</CardDescription>
                  </CardHeader>
                  <CardContent>
                    {logs.length === 0 ? (
                      <p className="text-sm text-muted-foreground text-center py-8">No requests yet. Use the tools above to get started.</p>
                    ) : (
                      <div className="space-y-2">
                        {logs.map(log => (
                          <div key={log.id} className="flex items-start gap-3 p-3 rounded-lg border text-sm">
                            <Badge variant={log.status === 'success' ? 'default' : 'destructive'} className="mt-0.5 shrink-0">
                              {log.status}
                            </Badge>
                            <div className="min-w-0 flex-1">
                              <div className="flex items-center gap-2">
                                <span className="font-mono font-medium">{log.method}</span>
                                <span className="text-xs text-muted-foreground">{log.duration}ms</span>
                              </div>
                              <p className="text-xs text-muted-foreground truncate mt-0.5">{log.preview}</p>
                            </div>
                            <span className="text-xs text-muted-foreground shrink-0">{log.timestamp}</span>
                          </div>
                        ))}
                      </div>
                    )}
                  </CardContent>
                </Card>
              </TabsContent>
            </Tabs>
          </>
        )}
      </main>
    </div>
  )
}

function tryFormatJson(str: string): string {
  try {
    return JSON.stringify(JSON.parse(str), null, 2)
  } catch {
    return str
  }
}

export default App
