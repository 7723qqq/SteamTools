using Avalonia.Controls.Shapes;
using FluentAvalonia.Core;

namespace BD.WTTS.UI.Views.Controls
{
    public partial class CarouselBanner : UserControl
    {
        /// <summary>
        /// Defines the <see cref="AutoScroll"/> property.
        /// </summary>
        public static readonly StyledProperty<bool> AutoScrollProperty =
            AvaloniaProperty.Register<CarouselBanner, bool>(nameof(AutoScroll), true);

        /// <summary>
        /// Defines the <see cref="AutoScrollInterval"/> property.
        /// </summary>
        public static readonly StyledProperty<int> AutoScrollIntervalProperty =
            AvaloniaProperty.Register<CarouselBanner, int>(nameof(AutoScrollInterval), 6000);

        /// <summary>
        /// Defines the Avalonia.Controls.ItemsControl.Items property.
        /// </summary>
        public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
            Carousel.ItemsSourceProperty.AddOwner<CarouselBanner>();

        /// <summary>
        /// Defines the Avalonia.Controls.ItemsControl.ItemTemplate property.
        /// </summary>
        public static readonly StyledProperty<IDataTemplate?> ItemTemplateProperty =
            Carousel.ItemTemplateProperty.AddOwner<CarouselBanner>();

        ///// <summary>
        ///// Defines the <see cref="GroupView"/> property.
        ///// </summary>
        //public static readonly StyledProperty<bool> GroupViewProperty =
        //    AvaloniaProperty.Register<CarouselBanner, bool>(nameof(GroupView), true);

        /// <summary>
        ///  Gets or sets the items to display.
        /// </summary>
        public IEnumerable? ItemsSource
        {
            get => GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }

        /// <summary>
        /// Gets or sets the data template used to display the items in the control.
        /// </summary>
        public IDataTemplate? ItemTemplate
        {
            get => GetValue(ItemTemplateProperty);
            set => SetValue(ItemTemplateProperty, value);
        }

        /// <summary>
        /// AutoScroll
        /// </summary>
        public bool AutoScroll
        {
            get => GetValue(AutoScrollProperty);
            set => SetValue(AutoScrollProperty, value);
        }

        /// <summary>
        /// 自动播放间隔时间（单位毫秒）
        /// </summary>
        public int AutoScrollInterval
        {
            get => GetValue(AutoScrollIntervalProperty);
            set => SetValue(AutoScrollIntervalProperty, value);
        }

        ///// <summary>
        ///// GroupView
        ///// </summary>
        //public bool GroupView
        //{
        //    get => GetValue(GroupViewProperty);
        //    set => SetValue(GroupViewProperty, value);
        //}

        private DispatcherTimer? _timer;
        private bool _isAttached;
        private ObservableCollection<KeyValuePair<int, string>>? _swipers;
        private int _lastActiveSwiperIndex = -1;
        private IDisposable? _itemCountSubscription;
        private IDisposable? _selectedIndexSubscription;

        public CarouselBanner()
        {
            InitializeComponent();
            Left.Command = ReactiveCommand.Create(SwiperPrevious);
            Right.Command = ReactiveCommand.Create(SwiperNext);

            //CarouselControl[!Carousel.Items] = this[!Items];
            CarouselControl[!Carousel.ItemsSourceProperty] = this[!ItemsSourceProperty];
            CarouselControl[!Carousel.ItemTemplateProperty] = this[!ItemTemplateProperty];
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _isAttached = true;
            _itemCountSubscription ??= CarouselControl.GetObservable(Carousel.ItemCountProperty)
                .Subscribe(_ => SwipersLoad());
            _selectedIndexSubscription ??= CarouselControl.GetObservable(Carousel.SelectedIndexProperty)
                .Subscribe(_ => SwipersLoad());
            SwipersLoad();
            UpdateTimer();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _isAttached = false;
            StopTimer();
            _itemCountSubscription?.Dispose();
            _itemCountSubscription = null;
            _selectedIndexSubscription?.Dispose();
            _selectedIndexSubscription = null;
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == AutoScrollProperty || change.Property == AutoScrollIntervalProperty)
                UpdateTimer();
        }

        private void UpdateTimer()
        {
            StopTimer();
            if (!_isAttached || !AutoScroll || AutoScrollInterval <= 0)
                return;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AutoScrollInterval) };
            _timer.Tick += OnTimerTick;
            _timer.Start();
        }

        private void StopTimer()
        {
            if (_timer == null)
                return;

            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            _timer = null;
        }

        private void OnTimerTick(object? sender, EventArgs e)
        {
            if (sender != _timer || !_isAttached || !AutoScroll)
                return;
            if (AutoScrollInterval <= 0)
            {
                StopTimer();
                return;
            }
            if (!IsPointerOver)
                SwiperNext();
        }

        private void CarouselBannerIndexButton_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is int index)
            {
                CarouselControl.SelectedIndex = index;
            }
        }

        private void SwipersLoad()
        {
            var itemCount = CarouselControl.ItemCount;
            if (itemCount <= 0)
            {
                Swiper.ItemsSource = null;
                _swipers = null;
                _lastActiveSwiperIndex = -1;
                return;
            }
            if (itemCount == 1)
            {
                Left.IsVisible = Right.IsVisible = Swiper.IsVisible = false;
                return;
            }

            Left.IsVisible = Right.IsVisible = Swiper.IsVisible = true;
            var index = CarouselControl.SelectedIndex < 0 ? 0 : Math.Min(CarouselControl.SelectedIndex, itemCount - 1);

            if (_swipers == null || _swipers.Count != itemCount)
            {
                var swipers = new ObservableCollection<KeyValuePair<int, string>>();
                for (var i = 0; i < itemCount; i++)
                {
                    swipers.Add(new KeyValuePair<int, string>(i, i == index ? "#FFFFFF" : "#ADADAD"));
                }
                _swipers = swipers;
                _lastActiveSwiperIndex = index;
                Swiper.ItemsSource = swipers;
            }
            else if (_lastActiveSwiperIndex != index)
            {
                if ((uint)_lastActiveSwiperIndex < (uint)_swipers.Count)
                    _swipers[_lastActiveSwiperIndex] = new KeyValuePair<int, string>(_lastActiveSwiperIndex, "#ADADAD");
                _swipers[index] = new KeyValuePair<int, string>(index, "#FFFFFF");
                _lastActiveSwiperIndex = index;
                if (!ReferenceEquals(Swiper.ItemsSource, _swipers))
                    Swiper.ItemsSource = _swipers;
            }
        }

        private void SwiperNext()
        {
            if (CarouselControl.ItemCount < 1)
                return;
            if (CarouselControl.SelectedIndex < CarouselControl.ItemCount - 1)
            {
                CarouselControl.Next();
            }
            else
            {
                CarouselControl.SelectedIndex = 0;
            }
        }

        private void SwiperPrevious()
        {
            if (CarouselControl.ItemCount < 1)
                return;
            if (CarouselControl.SelectedIndex > 0)
            {
                CarouselControl.Previous();
            }
            else
            {
                CarouselControl.SelectedIndex = CarouselControl.ItemCount - 1;
            }
        }
    }
}
