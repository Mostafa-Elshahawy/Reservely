export default function Loading() {
  return (
    <main aria-busy="true" className="min-h-screen bg-slate-50">
      <div className="h-60 bg-blue-900" />
      <div className="max-w-5xl mx-auto px-4 space-y-5 -mt-8 motion-safe:animate-pulse">
        {[1, 2, 3].map((i) => (
          <div key={i} className="rounded-2xl bg-white shadow-sm h-40" />
        ))}
      </div>
    </main>
  );
}
