import { Component } from "react";

// Catches render errors in its children and shows a short fallback instead of a blank screen.
export default class ErrorBoundary extends Component {
  constructor(props) {
    super(props);
    this.state = { error: null };
  }

  static getDerivedStateFromError(error) {
    return { error };
  }

  componentDidCatch(error, info) {
    console.error(error, info);
  }

  render() {
    const { error } = this.state;
    if (!error) {
      return this.props.children;
    }
    return (
      <div role="alert" data-testid="error-boundary" className="m-6 rounded-lg bg-white p-4 shadow dark:bg-slate-800">
        <p className="text-red-600 dark:text-red-400">Something went wrong: {error?.message ?? String(error)}</p>
        <button
          type="button"
          onClick={() => window.location.reload()}
          className="mt-3 rounded bg-slate-200 px-3 py-1 text-sm font-medium hover:bg-slate-300 dark:bg-slate-700 dark:hover:bg-slate-600"
        >
          Reload
        </button>
      </div>
    );
  }
}
