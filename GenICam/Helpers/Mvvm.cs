using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;


namespace GenICam.Mvvm
{
    /// <summary>
    /// Minimal INotifyPropertyChanged base (replaces the Prism dependency, issue 25)
    /// </summary>
    public abstract class BindableBase : INotifyPropertyChanged
    {
        /// <inheritdoc/>
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Raises <see cref="PropertyChanged"/></summary>
        protected void RaisePropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        /// <summary>Sets a field and raises <see cref="PropertyChanged"/> when it changed</summary>
        protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string propertyName = null)
        {
            if (Equals(storage, value)) return false;
            storage = value;
            RaisePropertyChanged(propertyName);
            return true;
        }
    }

    /// <summary>
    /// Minimal ICommand around a delegate (replaces Prism DelegateCommand)
    /// </summary>
    public class DelegateCommand : System.Windows.Input.ICommand
    {
        private readonly Action execute;
        private readonly Func<bool> canExecute;

        public DelegateCommand(Action execute, Func<bool> canExecute = null)
        {
            this.execute = execute ?? throw new ArgumentNullException(nameof(execute));
            this.canExecute = canExecute;
        }

        /// <inheritdoc/>
        public event EventHandler CanExecuteChanged;

        /// <inheritdoc/>
        public bool CanExecute(object parameter) => canExecute?.Invoke() ?? true;

        /// <inheritdoc/>
        public void Execute(object parameter) => execute();

        /// <summary>Raises <see cref="CanExecuteChanged"/></summary>
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Minimal ICommand with a parameter (replaces Prism DelegateCommand&lt;T&gt;)
    /// </summary>
    public class DelegateCommand<T> : System.Windows.Input.ICommand
    {
        private readonly Action<T> execute;
        private readonly Func<T, bool> canExecute;

        public DelegateCommand(Action<T> execute, Func<T, bool> canExecute = null)
        {
            this.execute = execute ?? throw new ArgumentNullException(nameof(execute));
            this.canExecute = canExecute;
        }

        /// <inheritdoc/>
        public event EventHandler CanExecuteChanged;

        /// <inheritdoc/>
        public bool CanExecute(object parameter) => canExecute?.Invoke(parameter is T t ? t : default) ?? true;

        /// <inheritdoc/>
        public void Execute(object parameter) => execute(parameter is T t ? t : default);

        /// <summary>Raises <see cref="CanExecuteChanged"/></summary>
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
